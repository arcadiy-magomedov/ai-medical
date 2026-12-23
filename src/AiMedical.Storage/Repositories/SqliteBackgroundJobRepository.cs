using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// SQLCipher-backed implementation of <see cref="IBackgroundJobRepository"/> enforcing lease-generation fencing (<c>H14</c>),
/// transactional <c>job_effect_receipts</c>, and <c>ready_to_deliver</c> outboxes (<c>H15</c>) inside per-user <c>medical.db</c> vaults.
/// </summary>
public sealed class SqliteBackgroundJobRepository : IBackgroundJobRepository
{
    private const string SelectJobColumnsSql = """
        SELECT job_id, patient_id, source_update_id, initiating_telegram_user_id,
               telegram_chat_id, message_thread_id, route_id, topic_purpose,
               dedicated_bot_user_id, auth_allowlist_revision, vault_mutation_seq_at_start,
               job_kind, job_status, current_stage, input_envelope_json, checkpoint_json,
               pending_elicitation_json, elicitation_expires_at_utc,
               verified_response_outbox_json, delivered_message_id,
               lease_owner_id, lease_generation, lease_expires_at_utc,
               progress_message_id, attempt_count, created_at_utc, updated_at_utc, completed_at_utc
        FROM background_jobs
        """;

    // The live worker retains ownership between staging the outbox and confirming delivery.
    private const string ClaimableJobSql = """
        (job_status = 'queued' OR
         (job_status IN ('running', 'ready_to_deliver') AND (lease_expires_at_utc IS NULL OR lease_expires_at_utc <= $now)))
        """;

    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly IControlPlaneRepository _controlPlane;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteBackgroundJobRepository"/> class.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="controlPlane">Control-plane repository used to resolve account KDF salts.</param>
    /// <param name="timeProvider">Optional deterministic clock source.</param>
    public SqliteBackgroundJobRepository(
        SqlCipherConnectionFactory connectionFactory,
        IControlPlaneRepository controlPlane,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(controlPlane);

        _connectionFactory = connectionFactory;
        _controlPlane = controlPlane;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<BackgroundJobRecord> EnqueueOrGetJobAsync(
        Guid userId,
        EnqueueBackgroundJobRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        SqliteValueCodec.EnsureJsonObject(request.InputEnvelopeJson, nameof(request));

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            long mutationSeq = await ReadPatientMutationSeqAsync(connection, request.PatientId, ct).ConfigureAwait(false);
            await InsertJobIgnoreConflictAsync(connection, request, mutationSeq, ct).ConfigureAwait(false);
            return await ReadByChatAndSourceUpdateAsync(connection, request.TelegramChatId, request.SourceUpdateId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Enqueued background job could not be reloaded.");
        }
    }

    /// <inheritdoc />
    public async Task<BackgroundJobRecord> EnqueueCoalescedStewardRebuildAsync(
        Guid userId,
        Guid patientId,
        long telegramChatId,
        long allowlistRevision,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            BackgroundJobRecord? existing = await FindQueuedStewardRebuildAsync(connection, patientId, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                return existing;
            }

            Guid jobId = UuidV7.NewUuidV7(nowUtc);
            long syntheticSourceId = -Math.Abs(BitConverter.ToInt64(jobId.ToByteArray(), 0));
            var req = new EnqueueBackgroundJobRequest(
                JobId: jobId,
                PatientId: patientId,
                SourceUpdateId: syntheticSourceId,
                InitiatingTelegramUserId: 0L,
                TelegramChatId: telegramChatId,
                MessageThreadId: 0,
                RouteId: null,
                TopicPurpose: TopicPurpose.Clinical,
                DedicatedBotUserId: null,
                AuthAllowlistRevision: Math.Max(1L, allowlistRevision),
                JobKind: BackgroundJobKind.StewardRebuild,
                InputEnvelopeJson: "{}",
                CreatedAtUtc: nowUtc);

            long mutationSeq = await ReadPatientMutationSeqAsync(connection, patientId, ct).ConfigureAwait(false);
            await InsertJobIgnoreConflictAsync(connection, req, mutationSeq, ct).ConfigureAwait(false);
            return await ReadJobByIdInternalAsync(connection, jobId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Coalesced Steward rebuild job could not be reloaded.");
        }
    }

    /// <inheritdoc />
    public async Task<BackgroundJobRecord?> GetJobByIdAsync(Guid userId, Guid jobId, CancellationToken ct)
    {
        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await ReadJobByIdInternalAsync(connection, jobId, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetPrecedingClinicalOutboxAsync(Guid userId, Guid jobId, CancellationToken ct)
    {
        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));
        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            // Insertion order disambiguates turns accepted in the same clock tick and excludes future turns on replay.
            cmd.CommandText = """
                SELECT previous.verified_response_outbox_json
                FROM background_jobs AS active
                JOIN background_jobs AS previous
                  ON previous.rowid < active.rowid
                 AND previous.patient_id = active.patient_id
                 AND previous.telegram_chat_id = active.telegram_chat_id
                 AND previous.message_thread_id = active.message_thread_id
                 AND previous.initiating_telegram_user_id = active.initiating_telegram_user_id
                 AND previous.topic_purpose = active.topic_purpose
                 AND previous.job_kind = active.job_kind
                WHERE active.job_id = $job AND active.job_kind = 'clinical_consultation'
                  AND previous.job_status = 'completed' AND previous.delivered_message_id IS NOT NULL
                  AND previous.verified_response_outbox_json IS NOT NULL
                  AND previous.completed_at_utc <= active.created_at_utc
                ORDER BY previous.rowid DESC LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$job", canonicalJobId);
            return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
    }

    /// <inheritdoc />
    public async Task<BackgroundJobRecord?> TryClaimJobAsync(
        Guid userId,
        Guid jobId,
        string workerOwnerId,
        TimeSpan leaseDuration,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerOwnerId);

        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));
        string nowIso = SqliteValueCodec.FormatUtc(nowUtc);
        string expiresIso = SqliteValueCodec.FormatUtc(nowUtc + leaseDuration);

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = CASE WHEN job_status = 'ready_to_deliver' THEN 'ready_to_deliver' ELSE 'running' END,
                    lease_owner_id = $owner,
                    lease_generation = lease_generation + 1,
                    lease_expires_at_utc = $expires,
                    attempt_count = attempt_count + 1,
                    updated_at_utc = $now
                WHERE job_id = $job_id AND
                """ + ClaimableJobSql;
            cmd.Parameters.AddWithValue("$owner", workerOwnerId);
            cmd.Parameters.AddWithValue("$expires", expiresIso);
            cmd.Parameters.AddWithValue("$now", nowIso);
            cmd.Parameters.AddWithValue("$job_id", canonicalJobId);

            int updated = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return updated == 1
                ? await ReadJobByIdInternalAsync(connection, jobId, ct).ConfigureAwait(false)
                : null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BackgroundJobRecord>> ListClaimableJobsAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        int maxResults,
        CancellationToken ct)
    {
        int clamped = Math.Clamp(maxResults <= 0 ? 20 : maxResults, 1, 200);
        string nowIso = SqliteValueCodec.FormatUtc(nowUtc);

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = SelectJobColumnsSql + " WHERE " + ClaimableJobSql + " ORDER BY created_at_utc ASC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$now", nowIso);
            cmd.Parameters.AddWithValue("$limit", clamped);

            List<BackgroundJobRecord> jobs = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    jobs.Add(MapJobRecord(reader));
                }
            }

            return jobs;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryAdvanceCheckpointAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        string nextStage,
        string checkpointJson,
        JobEffectReceiptRecord? effectReceipt,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nextStage);
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointJson);

        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));
        string nowIso = SqliteValueCodec.FormatUtc(updatedAtUtc);

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)tx;
                using SqliteCommand cmd = connection.CreateCommand();
                cmd.Transaction = sqliteTx;
                cmd.CommandText = """
                    UPDATE background_jobs
                    SET current_stage = $stage,
                        checkpoint_json = $checkpoint,
                        updated_at_utc = $now
                    WHERE job_id = $job_id
                      AND lease_generation = $gen
                      AND (current_stage <> 'prepare_plan' OR vault_mutation_seq_at_start = (
                          SELECT vault_mutation_seq FROM patients WHERE patient_id = background_jobs.patient_id))
                      AND job_status = 'running';
                    """;
                cmd.Parameters.AddWithValue("$stage", nextStage);
                cmd.Parameters.AddWithValue("$checkpoint", checkpointJson);
                cmd.Parameters.AddWithValue("$now", nowIso);
                cmd.Parameters.AddWithValue("$job_id", canonicalJobId);
                cmd.Parameters.AddWithValue("$gen", expectedLeaseGeneration);

                if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                {
                    return false;
                }

                if (effectReceipt is not null)
                {
                    await InsertEffectReceiptInternalAsync(connection, sqliteTx, canonicalJobId, effectReceipt, ct).ConfigureAwait(false);
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
                return true;
            }
        }
    }

    /// <inheritdoc />
    public async Task<JobEffectReceiptRecord?> GetEffectReceiptAsync(
        Guid userId,
        Guid jobId,
        string stepKey,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepKey);
        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT job_id, step_key, effect_entity_id, receipt_json, created_at_utc
                FROM job_effect_receipts
                WHERE job_id = $job_id AND step_key = $step_key;
                """;
            cmd.Parameters.AddWithValue("$job_id", canonicalJobId);
            cmd.Parameters.AddWithValue("$step_key", stepKey);

            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    return null;
                }

                return new JobEffectReceiptRecord(
                    JobId: Guid.ParseExact(reader.GetString(0), "D"),
                    StepKey: reader.GetString(1),
                    EffectEntityId: reader.GetString(2),
                    ReceiptJson: reader.GetString(3),
                    CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(4)));
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryStageReadyToDeliverAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        string outboxJson,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outboxJson);
        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));
        string nowIso = SqliteValueCodec.FormatUtc(updatedAtUtc);

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = 'ready_to_deliver',
                    current_stage = 'ready_to_deliver',
                    verified_response_outbox_json = $outbox,
                    updated_at_utc = $now
                WHERE job_id = $job_id
                  AND lease_generation = $gen
                  AND job_status = 'running';
                """;
            cmd.Parameters.AddWithValue("$outbox", outboxJson);
            cmd.Parameters.AddWithValue("$now", nowIso);
            cmd.Parameters.AddWithValue("$job_id", canonicalJobId);
            cmd.Parameters.AddWithValue("$gen", expectedLeaseGeneration);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        }
    }

    /// <inheritdoc />
    public Task<bool> TryMarkCompletedAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        int? deliveredMessageId,
        DateTimeOffset completedAtUtc,
        CancellationToken ct) =>
        TryMarkCompletedAsync(userId, jobId, expectedLeaseGeneration, deliveredMessageId, completedAtUtc, reviewJobId: null, ct);

    /// <summary>Atomically completes a delivery and optionally requests a private, read-only follow-up review.</summary>
    /// <param name="userId">Owning vault.</param>
    /// <param name="jobId">Source job.</param>
    /// <param name="expectedLeaseGeneration">Active fencing token.</param>
    /// <param name="deliveredMessageId">Delivered Telegram message.</param>
    /// <param name="completedAtUtc">Delivery timestamp.</param>
    /// <param name="reviewJobId">Optional private review referenced by the verified outbox.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>False if the lease is no longer current.</returns>
    public async Task<bool> TryMarkCompletedAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        int? deliveredMessageId,
        DateTimeOffset completedAtUtc,
        Guid? reviewJobId,
        CancellationToken ct)
    {
        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));
        string nowIso = SqliteValueCodec.FormatUtc(completedAtUtc);

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                using SqliteCommand cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = 'completed',
                    current_stage = 'completed',
                    delivered_message_id = $msg_id,
                    lease_expires_at_utc = NULL,
                    updated_at_utc = $now,
                    completed_at_utc = $now
                WHERE job_id = $job_id
                  AND lease_generation = $gen
                  AND job_status IN ('ready_to_deliver', 'running');
                """;
                cmd.Parameters.AddWithValue("$msg_id", SqliteValueCodec.FormatNullableObject(deliveredMessageId));
                cmd.Parameters.AddWithValue("$now", nowIso);
                cmd.Parameters.AddWithValue("$job_id", canonicalJobId);
                cmd.Parameters.AddWithValue("$gen", expectedLeaseGeneration);
                if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                {
                    return false;
                }

                if (reviewJobId is Guid reviewId)
                {
                    await InsertReviewJobAsync(connection, tx, canonicalJobId, reviewId, nowIso, ct).ConfigureAwait(false);
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
                return true;
            }
        }
    }

    private static async Task InsertReviewJobAsync(
        SqliteConnection connection, SqliteTransaction tx, string sourceJobId, Guid reviewId, string nowIso, CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO background_jobs (
                job_id, patient_id, source_update_id, initiating_telegram_user_id,
                telegram_chat_id, message_thread_id, route_id, topic_purpose, dedicated_bot_user_id,
                auth_allowlist_revision, vault_mutation_seq_at_start, job_kind, job_status,
                current_stage, input_envelope_json, created_at_utc, updated_at_utc)
            SELECT $review, j.patient_id, $synthetic, j.initiating_telegram_user_id,
                   j.telegram_chat_id, j.message_thread_id, j.route_id, j.topic_purpose, j.dedicated_bot_user_id,
                   j.auth_allowlist_revision, p.vault_mutation_seq, 'steward_rebuild', 'queued',
                   'prepare_plan', json_object('SourceJobId', j.job_id), $now, $now
            FROM background_jobs j JOIN patients p ON p.patient_id = j.patient_id
            WHERE j.job_id = $source AND j.job_kind = 'clinical_consultation'
              AND j.delivered_message_id IS NOT NULL AND j.verified_response_outbox_json IS NOT NULL;
            """;
        cmd.Parameters.AddWithValue("$review", VaultKeyManager.ValidateAndFormatUuidV7(reviewId, nameof(reviewId)));
        cmd.Parameters.AddWithValue("$synthetic", BitConverter.ToInt64(reviewId.ToByteArray(), 8) | long.MinValue);
        cmd.Parameters.AddWithValue("$source", sourceJobId);
        cmd.Parameters.AddWithValue("$now", nowIso);
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
        {
            throw new InvalidOperationException("Cannot schedule a private review without a delivered clinical reply.");
        }
    }

    /// <inheritdoc />
    public async Task<int> CancelActiveJobsInThreadAsync(
        Guid userId,
        long telegramChatId,
        int messageThreadId,
        DateTimeOffset cancelledAtUtc,
        CancellationToken ct)
    {
        string nowIso = SqliteValueCodec.FormatUtc(cancelledAtUtc);
        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = 'cancelled_by_user',
                    current_stage = 'cancelled_by_user',
                    lease_expires_at_utc = NULL,
                    updated_at_utc = $now,
                    completed_at_utc = $now
                WHERE telegram_chat_id = $chat_id
                  AND message_thread_id = $thread_id
                  AND job_status IN ('queued', 'running', 'awaiting_user_input');
                """;
            cmd.Parameters.AddWithValue("$now", nowIso);
            cmd.Parameters.AddWithValue("$chat_id", telegramChatId);
            cmd.Parameters.AddWithValue("$thread_id", messageThreadId);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryParkAwaitingUserInputAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        string nextStage,
        string checkpointJson,
        string pendingElicitationJson,
        DateTimeOffset elicitationExpiresAtUtc,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nextStage);
        SqliteValueCodec.EnsureJsonObject(checkpointJson, nameof(checkpointJson));
        SqliteValueCodec.EnsureJsonObject(pendingElicitationJson, nameof(pendingElicitationJson));

        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));
        string nowIso = SqliteValueCodec.FormatUtc(updatedAtUtc);
        string expiresIso = SqliteValueCodec.FormatUtc(elicitationExpiresAtUtc);

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = 'awaiting_user_input',
                    current_stage = $stage,
                    checkpoint_json = $checkpoint,
                    pending_elicitation_json = $pending,
                    elicitation_expires_at_utc = $expires,
                    lease_expires_at_utc = NULL,
                    updated_at_utc = $now
                WHERE job_id = $job_id
                  AND lease_generation = $gen
                  AND job_status = 'running';
                """;
            cmd.Parameters.AddWithValue("$stage", nextStage);
            cmd.Parameters.AddWithValue("$checkpoint", checkpointJson);
            cmd.Parameters.AddWithValue("$pending", pendingElicitationJson);
            cmd.Parameters.AddWithValue("$expires", expiresIso);
            cmd.Parameters.AddWithValue("$now", nowIso);
            cmd.Parameters.AddWithValue("$job_id", canonicalJobId);
            cmd.Parameters.AddWithValue("$gen", expectedLeaseGeneration);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        }
    }

    /// <inheritdoc />
    public async Task MarkTerminatedAsync(
        Guid userId,
        Guid jobId,
        BackgroundJobStatus terminalStatus,
        string stageReason,
        DateTimeOffset terminatedAtUtc,
        CancellationToken ct)
    {
        string wireStatus = terminalStatus switch
        {
            BackgroundJobStatus.CancelledAuthRevoked => "cancelled_auth_revoked",
            BackgroundJobStatus.CancelledByUser => "cancelled_by_user",
            _ => "failed",
        };
        string canonicalJobId = VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId));
        string nowIso = SqliteValueCodec.FormatUtc(terminatedAtUtc);

        SqliteConnection connection = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = $status,
                    current_stage = $stage,
                    lease_expires_at_utc = NULL,
                    updated_at_utc = $now,
                    completed_at_utc = $now
                WHERE job_id = $job_id
                  AND job_status NOT IN ('completed', 'cancelled_by_user', 'cancelled_auth_revoked');
                """;
            cmd.Parameters.AddWithValue("$status", wireStatus);
            cmd.Parameters.AddWithValue("$stage", string.IsNullOrWhiteSpace(stageReason) ? wireStatus : stageReason);
            cmd.Parameters.AddWithValue("$now", nowIso);
            cmd.Parameters.AddWithValue("$job_id", canonicalJobId);
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<SqliteConnection> OpenMigratedVaultAsync(Guid userId, CancellationToken ct)
    {
        AccountRecord account = await _controlPlane.GetAccountByIdAsync(userId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Account '{UuidV7.FormatCanonical(userId)}' does not exist.");

        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(userId, account.VaultKdfSalt, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        return await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, account.VaultKdfSalt, ct).ConfigureAwait(false);
    }

    private static async Task<long> ReadPatientMutationSeqAsync(SqliteConnection connection, Guid patientId, CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT vault_mutation_seq FROM patients WHERE patient_id = $patient_id;";
        cmd.Parameters.AddWithValue("$patient_id", VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId)));
        object? val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return val is long seq ? seq : 1L;
    }

    private static async Task InsertJobIgnoreConflictAsync(
        SqliteConnection connection,
        EnqueueBackgroundJobRequest request,
        long mutationSeq,
        CancellationToken ct)
    {
        string nowIso = SqliteValueCodec.FormatUtc(request.CreatedAtUtc);
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO background_jobs (
                job_id, patient_id, source_update_id, initiating_telegram_user_id,
                telegram_chat_id, message_thread_id, route_id, topic_purpose,
                dedicated_bot_user_id, auth_allowlist_revision, vault_mutation_seq_at_start,
                job_kind, job_status, current_stage, input_envelope_json,
                created_at_utc, updated_at_utc
            )
            VALUES (
                $job_id, $patient_id, $source_id, $tg_user_id,
                $chat_id, $thread_id, $route_id, $purpose,
                $bot_id, $rev, $mut_seq,
                $kind, 'queued', 'queued', $envelope,
                $now, $now
            );
            """;
        cmd.Parameters.AddWithValue("$job_id", VaultKeyManager.ValidateAndFormatUuidV7(request.JobId, nameof(request)));
        cmd.Parameters.AddWithValue("$patient_id", VaultKeyManager.ValidateAndFormatUuidV7(request.PatientId, nameof(request)));
        cmd.Parameters.AddWithValue("$source_id", request.SourceUpdateId);
        cmd.Parameters.AddWithValue("$tg_user_id", request.InitiatingTelegramUserId);
        cmd.Parameters.AddWithValue("$chat_id", request.TelegramChatId);
        cmd.Parameters.AddWithValue("$thread_id", request.MessageThreadId);
        cmd.Parameters.AddWithValue("$route_id", SqliteValueCodec.FormatNullableGuid(request.RouteId));
        cmd.Parameters.AddWithValue("$purpose", SqliteValueCodec.ToWireEnum(request.TopicPurpose));
        cmd.Parameters.AddWithValue("$bot_id", SqliteValueCodec.FormatNullableObject(request.DedicatedBotUserId));
        cmd.Parameters.AddWithValue("$rev", Math.Max(1L, request.AuthAllowlistRevision));
        cmd.Parameters.AddWithValue("$mut_seq", mutationSeq);
        cmd.Parameters.AddWithValue("$kind", FormatJobKind(request.JobKind));
        cmd.Parameters.AddWithValue("$envelope", request.InputEnvelopeJson);
        cmd.Parameters.AddWithValue("$now", nowIso);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertEffectReceiptInternalAsync(
        SqliteConnection connection,
        SqliteTransaction tx,
        string canonicalJobId,
        JobEffectReceiptRecord receipt,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO job_effect_receipts (
                job_id, step_key, effect_entity_id, receipt_json, created_at_utc
            )
            VALUES ($job_id, $step_key, $entity_id, $json, $created_at);
            """;
        cmd.Parameters.AddWithValue("$job_id", canonicalJobId);
        cmd.Parameters.AddWithValue("$step_key", receipt.StepKey);
        cmd.Parameters.AddWithValue("$entity_id", receipt.EffectEntityId);
        cmd.Parameters.AddWithValue("$json", receipt.ReceiptJson);
        cmd.Parameters.AddWithValue("$created_at", SqliteValueCodec.FormatUtc(receipt.CreatedAtUtc));
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<BackgroundJobRecord?> FindQueuedStewardRebuildAsync(
        SqliteConnection connection,
        Guid patientId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = SelectJobColumnsSql + """

            WHERE patient_id = $patient_id
              AND job_kind = 'steward_rebuild'
              AND current_stage = 'queued'
              AND job_status = 'queued'
            ORDER BY created_at_utc DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$patient_id", VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId)));
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapJobRecord(reader) : null;
        }
    }

    private static async Task<BackgroundJobRecord?> ReadJobByIdInternalAsync(
        SqliteConnection connection,
        Guid jobId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = SelectJobColumnsSql + " WHERE job_id = $job_id;";
        cmd.Parameters.AddWithValue("$job_id", VaultKeyManager.ValidateAndFormatUuidV7(jobId, nameof(jobId)));
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapJobRecord(reader) : null;
        }
    }

    private static async Task<BackgroundJobRecord?> ReadByChatAndSourceUpdateAsync(
        SqliteConnection connection,
        long chatId,
        long sourceUpdateId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = SelectJobColumnsSql + " WHERE telegram_chat_id = $chat_id AND source_update_id = $source_id;";
        cmd.Parameters.AddWithValue("$chat_id", chatId);
        cmd.Parameters.AddWithValue("$source_id", sourceUpdateId);
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapJobRecord(reader) : null;
        }
    }

    private static BackgroundJobRecord MapJobRecord(SqliteDataReader reader) =>
        new(
            JobId: Guid.ParseExact(reader.GetString(0), "D"),
            PatientId: Guid.ParseExact(reader.GetString(1), "D"),
            SourceUpdateId: reader.GetInt64(2),
            InitiatingTelegramUserId: reader.GetInt64(3),
            TelegramChatId: reader.GetInt64(4),
            MessageThreadId: reader.GetInt32(5),
            RouteId: SqliteValueCodec.ReadNullableGuid(reader, 6),
            TopicPurpose: SqliteValueCodec.ParseWireEnum<TopicPurpose>(reader.GetString(7)),
            DedicatedBotUserId: SqliteValueCodec.ReadNullableInt64(reader, 8),
            AuthAllowlistRevision: reader.GetInt64(9),
            VaultMutationSeqAtStart: reader.GetInt64(10),
            JobKind: ParseJobKind(reader.GetString(11)),
            JobStatus: ParseJobStatus(reader.GetString(12)),
            CurrentStage: reader.GetString(13),
            InputEnvelopeJson: reader.GetString(14),
            CheckpointJson: reader.GetString(15),
            PendingElicitationJson: reader.IsDBNull(16) ? null : reader.GetString(16),
            ElicitationExpiresAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 17),
            VerifiedResponseOutboxJson: reader.IsDBNull(18) ? null : reader.GetString(18),
            DeliveredMessageId: SqliteValueCodec.ReadNullableInt32(reader, 19),
            LeaseOwnerId: reader.IsDBNull(20) ? null : reader.GetString(20),
            LeaseGeneration: reader.GetInt64(21),
            LeaseExpiresAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 22),
            ProgressMessageId: SqliteValueCodec.ReadNullableInt32(reader, 23),
            AttemptCount: reader.GetInt32(24),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(25)),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(26)),
            CompletedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 27));

    private static string FormatJobKind(BackgroundJobKind kind) =>
        kind switch
        {
            BackgroundJobKind.ClinicalConsultation => "clinical_consultation",
            BackgroundJobKind.DocumentMultimodalIngest => "document_multimodal_ingest",
            _ => "steward_rebuild",
        };

    private static BackgroundJobKind ParseJobKind(string raw) =>
        raw switch
        {
            "clinical_consultation" => BackgroundJobKind.ClinicalConsultation,
            "document_multimodal_ingest" => BackgroundJobKind.DocumentMultimodalIngest,
            _ => BackgroundJobKind.StewardRebuild,
        };

    private static BackgroundJobStatus ParseJobStatus(string raw) =>
        raw switch
        {
            "queued" => BackgroundJobStatus.Queued,
            "running" => BackgroundJobStatus.Running,
            "awaiting_user_input" => BackgroundJobStatus.AwaitingUserInput,
            "ready_to_deliver" => BackgroundJobStatus.ReadyToDeliver,
            "completed" => BackgroundJobStatus.Completed,
            "cancelled_by_user" => BackgroundJobStatus.CancelledByUser,
            "cancelled_auth_revoked" => BackgroundJobStatus.CancelledAuthRevoked,
            _ => BackgroundJobStatus.Failed,
        };
}
