using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// SQLCipher repository managing <c>ui_sessions</c>, <c>ui_session_events</c>, and <c>patient_intake_submissions</c>,
/// enforcing single-winner <c>BEGIN IMMEDIATE</c> Compare-and-Swap intake resolution (<c>F6</c>) and strict contiguous
/// <c>seq == last_processed_seq + 1</c> event ordering with SHA-256 retry deduplication (<c>F9</c>).
/// </summary>
public sealed class SqliteUiSessionRepository
{
    private const string SelectSessionColumnsSql = """
        SELECT ui_session_id, patient_id, parent_job_id, bound_extraction_id, bound_routine_id,
               telegram_chat_id, message_thread_id, authenticating_bot_user_id, topic_purpose,
               mode, primary_kind, mailbox_id, boot_key_b64, surface_rev,
               surface_spec_json, current_state_json, telegram_message_id,
               last_processed_seq, last_published_relay_epoch, status,
               created_at_utc, expires_at_utc, updated_at_utc
        FROM ui_sessions
        """;

    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly IControlPlaneRepository _controlPlane;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteUiSessionRepository"/> class.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="controlPlane">Control-plane repository used to resolve per-account KDF salts.</param>
    /// <param name="timeProvider">Optional deterministic clock source.</param>
    public SqliteUiSessionRepository(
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

    /// <summary>
    /// Persists a new <c>ui_sessions</c> row inside the user's encrypted <c>medical.db</c> vault.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="request">Session creation parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="UiSessionRecord"/>.</returns>
    public async Task<UiSessionRecord> CreateSessionAsync(
        Guid userId,
        CreateUiSessionRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        SqliteValueCodec.EnsureJsonObject(request.SurfaceSpecJson, nameof(request));
        SqliteValueCodec.EnsureJsonObject(request.CurrentStateJson, nameof(request));

        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            await InsertSessionRowAsync(conn, request, ct).ConfigureAwait(false);
            return await ReadSessionByIdInternalAsync(conn, request.UiSessionId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Persisted ui_session row could not be reloaded.");
        }
    }

    /// <summary>
    /// Loads a <see cref="UiSessionRecord"/> by canonical <paramref name="uiSessionId"/>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="uiSessionId">Session UUIDv7.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Matching <see cref="UiSessionRecord"/>, or <see langword="null"/>.</returns>
    public async Task<UiSessionRecord?> GetByIdAsync(Guid userId, Guid uiSessionId, CancellationToken ct)
    {
        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            return await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Loads a <see cref="UiSessionRecord"/> by opaque <paramref name="mailboxId"/> within <paramref name="userId"/>'s vault.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="mailboxId">Opaque 128-bit base64url mailbox ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Matching <see cref="UiSessionRecord"/>, or <see langword="null"/>.</returns>
    public async Task<UiSessionRecord?> GetByMailboxIdAsync(Guid userId, string mailboxId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(mailboxId))
        {
            return null;
        }

        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = SelectSessionColumnsSql + " WHERE mailbox_id = $mailbox_id;";
            cmd.Parameters.AddWithValue("$mailbox_id", mailboxId.Trim());
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapSessionRecord(reader) : null;
            }
        }
    }

    /// <summary>
    /// Attaches the delivered Telegram message ID to an existing <c>ui_sessions</c> row.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="uiSessionId">Session UUIDv7.</param>
    /// <param name="telegramMessageId">Delivered Telegram message ID.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task AttachTelegramMessageIdAsync(
        Guid userId,
        Guid uiSessionId,
        int telegramMessageId,
        CancellationToken ct)
    {
        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE ui_sessions
                SET telegram_message_id = $msg_id,
                    updated_at_utc = $now
                WHERE ui_session_id = $sid;
                """;
            cmd.Parameters.AddWithValue("$msg_id", telegramMessageId);
            cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(_timeProvider.GetUtcNow()));
            cmd.Parameters.AddWithValue("$sid", VaultKeyManager.ValidateAndFormatUuidV7(uiSessionId, nameof(uiSessionId)));
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Records the latest <c>relayEpochId</c> under which this session's mailbox metadata was provisioned (<c>F10</c>).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="uiSessionId">Session UUIDv7.</param>
    /// <param name="relayEpoch">Relay epoch identifier.</param>
    /// <param name="nowUtc">Current UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task UpdateLastPublishedRelayEpochAsync(
        Guid userId,
        Guid uiSessionId,
        string relayEpoch,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relayEpoch);
        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE ui_sessions
                SET last_published_relay_epoch = $epoch,
                    updated_at_utc = $now
                WHERE ui_session_id = $sid;
                """;
            cmd.Parameters.AddWithValue("$epoch", relayEpoch);
            cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(nowUtc));
            cmd.Parameters.AddWithValue("$sid", VaultKeyManager.ValidateAndFormatUuidV7(uiSessionId, nameof(uiSessionId)));
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Lists all non-expired open <c>ui_sessions</c> (<c>awaiting_submission</c>, <c>active</c>, or <c>safety_held</c>) for relay epoch reconciliation (<c>F10</c>).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="nowUtc">Current UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Active <see cref="UiSessionRecord"/> rows.</returns>
    public async Task<IReadOnlyList<UiSessionRecord>> ListActiveSessionsAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = SelectSessionColumnsSql + """

                WHERE status IN ('awaiting_submission', 'active', 'safety_held')
                  AND expires_at_utc > $now
                ORDER BY created_at_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(nowUtc));
            return await ReadSessionListAsync(cmd, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Finds the newest non-expired <c>awaiting_submission</c> intake session in a given Telegram thread (<c>F6</c>).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="telegramChatId">Private Telegram chat ID.</param>
    /// <param name="messageThreadId">Forum Topic ID.</param>
    /// <param name="nowUtc">Current UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Pending <see cref="UiSessionRecord"/>, or <see langword="null"/>.</returns>
    public async Task<UiSessionRecord?> GetLatestPendingIntakeInThreadAsync(
        Guid userId,
        long telegramChatId,
        int messageThreadId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = SelectSessionColumnsSql + """

                WHERE telegram_chat_id = $chat_id
                  AND message_thread_id = $thread_id
                  AND status = 'awaiting_submission'
                  AND expires_at_utc > $now
                ORDER BY created_at_utc DESC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$chat_id", telegramChatId);
            cmd.Parameters.AddWithValue("$thread_id", messageThreadId);
            cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(nowUtc));
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapSessionRecord(reader) : null;
            }
        }
    }

    /// <summary>
    /// Atomically transitions all open <c>ui_sessions</c> in <paramref name="userId"/>'s vault to <c>revoked</c> and returns
    /// all mailbox IDs so <c>Bot.Host</c> can immediately issue <c>DELETE /v1/mailboxes/{mailboxId}</c> (<c>F2</c>).
    /// </summary>
    /// <param name="userId">Account UUIDv7.</param>
    /// <param name="nowUtc">Revocation UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>All mailbox IDs recorded for the account.</returns>
    public async Task<IReadOnlyList<string>> RevokeAllUserSessionsAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string vaultDb = _connectionFactory.KeyManager.GetUserMedicalDatabasePath(userId);
        if (!File.Exists(vaultDb))
        {
            return [];
        }

        AccountRecord? account = await _controlPlane.GetAccountByIdAsync(userId, ct).ConfigureAwait(false);
        if (account is null)
        {
            return [];
        }

        SqliteConnection conn = await _connectionFactory
            .OpenMedicalVaultConnectionAsync(userId, account.VaultKdfSalt, ct)
            .ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using (SqliteCommand revokeCmd = conn.CreateCommand())
            {
                revokeCmd.CommandText = """
                    UPDATE ui_sessions
                    SET status = 'revoked',
                        updated_at_utc = $now
                    WHERE status IN ('awaiting_submission', 'active', 'safety_held');
                    """;
                revokeCmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(nowUtc));
                _ = await revokeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return await ReadAllMailboxIdsAsync(conn, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Invalidates all open <c>ui_sessions</c> pinned to a specific <paramref name="managedBotUserId"/> (for example, when its token rotates; <c>F18</c>)
    /// and returns the affected mailbox IDs for immediate relay deletion.
    /// </summary>
    /// <param name="userId">Account UUIDv7.</param>
    /// <param name="managedBotUserId">Pinned managed specialist bot user ID (<c>&gt; 0</c>).</param>
    /// <param name="nowUtc">Invalidation UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Mailbox IDs invalidated for the managed bot.</returns>
    public async Task<IReadOnlyList<string>> InvalidateSessionsForManagedBotAsync(
        Guid userId,
        long managedBotUserId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (managedBotUserId <= 0)
        {
            return [];
        }

        string vaultDb = _connectionFactory.KeyManager.GetUserMedicalDatabasePath(userId);
        if (!File.Exists(vaultDb))
        {
            return [];
        }

        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            List<string> mailboxes = await ReadOpenMailboxesForBotAsync(conn, managedBotUserId, ct).ConfigureAwait(false);
            if (mailboxes.Count == 0)
            {
                return [];
            }

            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE ui_sessions
                SET status = 'revoked',
                    updated_at_utc = $now
                WHERE authenticating_bot_user_id = $bot_id
                  AND status IN ('awaiting_submission', 'active', 'safety_held');
                """;
            cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(nowUtc));
            cmd.Parameters.AddWithValue("$bot_id", managedBotUserId);
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return mailboxes;
        }
    }

    private static async Task<List<string>> ReadOpenMailboxesForBotAsync(
        SqliteConnection conn,
        long managedBotUserId,
        CancellationToken ct)
    {
        List<string> ids = [];
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT mailbox_id
            FROM ui_sessions
            WHERE authenticating_bot_user_id = $bot_id
              AND status IN ('awaiting_submission', 'active', 'safety_held');
            """;
        cmd.Parameters.AddWithValue("$bot_id", managedBotUserId);
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ids.Add(reader.GetString(0));
            }
        }

        return ids;
    }

    /// <summary>
    /// Executes the single-winner <c>BEGIN IMMEDIATE</c> Compare-and-Swap across Mini App submit, chat fallback, <c>Stop</c>, and expiry (<c>SPEC-13</c> Section 5.2, <c>F6</c>).
    /// </summary>
    public async Task<IntakeResolutionResult> TryResolveIntakeSessionAtomicallyAsync(
        Guid userId,
        Guid patientId,
        Guid uiSessionId,
        UiSessionStatus terminalStatus,
        IntakeSubmissionSourceChannel? sourceChannel,
        ValidatedIntakePayloadDto? validatedPayload,
        int? eventSeq,
        string? eventPayloadSha256Hex,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string patId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        string sid = VaultKeyManager.ValidateAndFormatUuidV7(uiSessionId, nameof(uiSessionId));

        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            await BeginImmediateTransactionAsync(conn, ct).ConfigureAwait(false);
            bool committed = false;
            try
            {
                IntakeResolutionResult outcome = await ExecuteIntakeCasCoreAsync(
                    conn, patientId, uiSessionId, patId, sid, terminalStatus, sourceChannel, validatedPayload, eventSeq, eventPayloadSha256Hex, nowUtc, ct)
                    .ConfigureAwait(false);
                await CommitRawTransactionAsync(conn, ct).ConfigureAwait(false);
                committed = true;
                return outcome;
            }
            finally
            {
                if (!committed)
                {
                    await TryRollbackRawTransactionAsync(conn).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// Processes a client interaction event under <c>BEGIN IMMEDIATE</c>, enforcing strict contiguous <c>seq == last_processed_seq + 1</c>,
    /// idempotent SHA-256 retry deduplication, and <c>409</c> gap/conflict rejection (<c>SPEC-13</c> Section 7.2, <c>F9</c>).
    /// </summary>
    public async Task<UiEventApplyResult> TryApplyContiguousEventAsync(
        Guid userId,
        Guid patientId,
        Guid uiSessionId,
        int seq,
        string eventKind,
        string canonicalPayloadJson,
        Func<UiSessionRecord, (string NextStateJson, UiSessionStatus NextStatus, int NextSurfaceRev)> stateProjector,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seq, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventKind);
        ArgumentNullException.ThrowIfNull(canonicalPayloadJson);
        ArgumentNullException.ThrowIfNull(stateProjector);

        string patId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        string sid = VaultKeyManager.ValidateAndFormatUuidV7(uiSessionId, nameof(uiSessionId));
        string payloadSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPayloadJson)));

        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            await BeginImmediateTransactionAsync(conn, ct).ConfigureAwait(false);
            bool committed = false;
            try
            {
                UiEventApplyResult result = await EvaluateAndPersistContiguousEventAsync(
                    conn, uiSessionId, patId, sid, seq, eventKind, payloadSha, stateProjector, nowUtc, ct)
                    .ConfigureAwait(false);
                await CommitRawTransactionAsync(conn, ct).ConfigureAwait(false);
                committed = true;
                return result;
            }
            finally
            {
                if (!committed)
                {
                    await TryRollbackRawTransactionAsync(conn).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// Loads a persisted <see cref="PatientIntakeSubmissionRecord"/> by <paramref name="submissionId"/>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7.</param>
    /// <param name="patientId">Owning patient UUIDv7.</param>
    /// <param name="submissionId">Submission UUIDv7.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Matching <see cref="PatientIntakeSubmissionRecord"/>, or <see langword="null"/>.</returns>
    public async Task<PatientIntakeSubmissionRecord?> GetIntakeSubmissionByIdAsync(
        Guid userId,
        Guid patientId,
        Guid submissionId,
        CancellationToken ct)
    {
        string patId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        string subId = VaultKeyManager.ValidateAndFormatUuidV7(submissionId, nameof(submissionId));

        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT submission_id, patient_id, ui_session_id, source_channel, validated_answers_json, submitted_at_utc
                FROM patient_intake_submissions
                WHERE patient_id = $pat_id AND submission_id = $sub_id;
                """;
            cmd.Parameters.AddWithValue("$pat_id", patId);
            cmd.Parameters.AddWithValue("$sub_id", subId);
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapIntakeSubmission(reader) : null;
            }
        }
    }

    private static async Task<IntakeResolutionResult> ExecuteIntakeCasCoreAsync(
        SqliteConnection conn,
        Guid patientId,
        Guid uiSessionId,
        string patId,
        string sid,
        UiSessionStatus terminalStatus,
        IntakeSubmissionSourceChannel? sourceChannel,
        ValidatedIntakePayloadDto? validatedPayload,
        int? eventSeq,
        string? eventPayloadSha256Hex,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSessionRecord? existing = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
        if (existing is null || existing.PatientId != patientId)
        {
            return new IntakeResolutionResult(IntakeCasOutcome.NotFound, null, null);
        }

        string nowIso = SqliteValueCodec.FormatUtc(nowUtc);
        string answersJson = validatedPayload is null ? "{}" : JsonSerializer.Serialize(validatedPayload);
        int nextSeq = eventSeq is int s && s == existing.LastProcessedSeq + 1 ? s : existing.LastProcessedSeq;

        int updatedRows = await ExecuteCasSessionUpdateSqlAsync(conn, sid, patId, terminalStatus, answersJson, nextSeq, nowIso, ct)
            .ConfigureAwait(false);
        if (updatedRows != 1)
        {
            UiSessionRecord? reloadedLoser = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
            return new IntakeResolutionResult(IntakeCasOutcome.AlreadyResolved, reloadedLoser, null);
        }

        if (nextSeq > existing.LastProcessedSeq && !string.IsNullOrWhiteSpace(eventPayloadSha256Hex))
        {
            await InsertSessionEventRowAsync(conn, sid, patId, nextSeq, eventPayloadSha256Hex, "form_submitted", nowIso, ct)
                .ConfigureAwait(false);
        }

        PatientIntakeSubmissionRecord? submission = null;
        if (validatedPayload is not null && sourceChannel is IntakeSubmissionSourceChannel ch)
        {
            submission = await InsertIntakeSubmissionRowAsync(conn, patientId, uiSessionId, patId, sid, ch, validatedPayload, answersJson, nowUtc, nowIso, ct)
                .ConfigureAwait(false);
        }

        if (existing.ParentJobId is Guid parentJobId)
        {
            await AdvanceParentJobOnIntakeResolutionAsync(conn, parentJobId, uiSessionId, terminalStatus, submission?.SubmissionId, nowIso, ct)
                .ConfigureAwait(false);
        }

        UiSessionRecord? updated = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
        return new IntakeResolutionResult(IntakeCasOutcome.Won, updated, submission);
    }

    private static async Task<int> ExecuteCasSessionUpdateSqlAsync(
        SqliteConnection conn,
        string sid,
        string patId,
        UiSessionStatus terminalStatus,
        string winningStateJson,
        int nextSeq,
        string nowIso,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ui_sessions
            SET status = $terminal_status,
                current_state_json = $winning_payload_json,
                last_processed_seq = $next_seq,
                surface_rev = surface_rev + 1,
                updated_at_utc = $now_utc
            WHERE ui_session_id = $ui_session_id
              AND patient_id = $patient_id
              AND status = 'awaiting_submission';
            """;
        cmd.Parameters.AddWithValue("$terminal_status", SqliteValueCodec.ToWireEnum(terminalStatus));
        cmd.Parameters.AddWithValue("$winning_payload_json", winningStateJson);
        cmd.Parameters.AddWithValue("$next_seq", nextSeq);
        cmd.Parameters.AddWithValue("$now_utc", nowIso);
        cmd.Parameters.AddWithValue("$ui_session_id", sid);
        cmd.Parameters.AddWithValue("$patient_id", patId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<PatientIntakeSubmissionRecord> InsertIntakeSubmissionRowAsync(
        SqliteConnection conn,
        Guid patientId,
        Guid uiSessionId,
        string patId,
        string sid,
        IntakeSubmissionSourceChannel channel,
        ValidatedIntakePayloadDto payload,
        string answersJson,
        DateTimeOffset nowUtc,
        string nowIso,
        CancellationToken ct)
    {
        Guid submissionId = UuidV7.NewUuidV7(nowUtc);
        string subIdText = UuidV7.FormatCanonical(submissionId);
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO patient_intake_submissions (
                submission_id, patient_id, ui_session_id, source_channel, validated_answers_json, submitted_at_utc
            ) VALUES (
                $sub_id, $pat_id, $sid, $channel, $json, $now
            );
            """;
        cmd.Parameters.AddWithValue("$sub_id", subIdText);
        cmd.Parameters.AddWithValue("$pat_id", patId);
        cmd.Parameters.AddWithValue("$sid", sid);
        cmd.Parameters.AddWithValue("$channel", SqliteValueCodec.ToWireEnum(channel));
        cmd.Parameters.AddWithValue("$json", answersJson);
        cmd.Parameters.AddWithValue("$now", nowIso);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return new PatientIntakeSubmissionRecord(
            submissionId,
            patientId,
            uiSessionId,
            channel,
            payload,
            answersJson,
            nowUtc);
    }

    private static async Task AdvanceParentJobOnIntakeResolutionAsync(
        SqliteConnection conn,
        Guid parentJobId,
        Guid uiSessionId,
        UiSessionStatus terminalStatus,
        Guid? submissionId,
        string nowIso,
        CancellationToken ct)
    {
        string jobIdText = UuidV7.FormatCanonical(parentJobId);
        using SqliteCommand cmd = conn.CreateCommand();
        if (terminalStatus is UiSessionStatus.Completed or UiSessionStatus.SupersededByChat)
        {
            string resumeCheckpoint = JsonSerializer.Serialize(new
            {
                stage = "post_intake_resume",
                uiSessionId = UuidV7.FormatCanonical(uiSessionId),
                submissionId = submissionId.HasValue ? UuidV7.FormatCanonical(submissionId.Value) : null,
            });
            cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = 'queued',
                    current_stage = 'post_intake_resume',
                    checkpoint_json = json_patch(COALESCE(checkpoint_json, '{}'), $checkpoint),
                    lease_expires_at_utc = NULL,
                    updated_at_utc = $now
                WHERE job_id = $job_id
                  AND job_status = 'awaiting_user_input';
                """;
            cmd.Parameters.AddWithValue("$checkpoint", resumeCheckpoint);
        }
        else
        {
            string targetJobStatus = terminalStatus == UiSessionStatus.Cancelled ? "cancelled_by_user" : "failed";
            cmd.CommandText = """
                UPDATE background_jobs
                SET job_status = $status,
                    current_stage = $status,
                    lease_expires_at_utc = NULL,
                    updated_at_utc = $now,
                    completed_at_utc = $now
                WHERE job_id = $job_id
                  AND job_status = 'awaiting_user_input';
                """;
            cmd.Parameters.AddWithValue("$status", targetJobStatus);
        }

        cmd.Parameters.AddWithValue("$now", nowIso);
        cmd.Parameters.AddWithValue("$job_id", jobIdText);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<UiEventApplyResult> EvaluateAndPersistContiguousEventAsync(
        SqliteConnection conn,
        Guid uiSessionId,
        string patId,
        string sid,
        int seq,
        string eventKind,
        string payloadSha,
        Func<UiSessionRecord, (string NextStateJson, UiSessionStatus NextStatus, int NextSurfaceRev)> stateProjector,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSessionRecord? session = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
        if (session is null
            || !string.Equals(UuidV7.FormatCanonical(session.PatientId), patId, StringComparison.Ordinal)
            || session.Status is UiSessionStatus.Revoked or UiSessionStatus.Cancelled or UiSessionStatus.Expired
            || nowUtc > session.ExpiresAtUtc)
        {
            UiSessionStatus inactiveStatus = session?.Status ?? UiSessionStatus.Revoked;
            return new UiEventApplyResult(UiEventSeqOutcome.SessionInactive, 1, session?.LastProcessedSeq ?? 0, session?.CurrentStateJson ?? "{}", inactiveStatus);
        }

        if (seq <= session.LastProcessedSeq)
        {
            string? recordedSha = await ReadRecordedEventShaAsync(conn, sid, seq, ct).ConfigureAwait(false);
            UiEventSeqOutcome dupOutcome = string.Equals(recordedSha, payloadSha, StringComparison.Ordinal)
                ? UiEventSeqOutcome.DuplicateRetry
                : UiEventSeqOutcome.ConflictNeedsResync;
            return new UiEventApplyResult(dupOutcome, session.LastProcessedSeq + 1, session.LastProcessedSeq, session.CurrentStateJson, session.Status);
        }

        if (seq > session.LastProcessedSeq + 1)
        {
            return new UiEventApplyResult(
                UiEventSeqOutcome.GapDetected,
                session.LastProcessedSeq + 1,
                session.LastProcessedSeq,
                session.CurrentStateJson,
                session.Status);
        }

        (string nextStateJson, UiSessionStatus nextStatus, int nextSurfaceRev) = stateProjector(session);
        SqliteValueCodec.EnsureJsonObject(nextStateJson, nameof(stateProjector));
        string nowIso = SqliteValueCodec.FormatUtc(nowUtc);

        await InsertSessionEventRowAsync(conn, sid, patId, seq, payloadSha, eventKind, nowIso, ct).ConfigureAwait(false);
        await UpdateSessionStateAndSeqAsync(conn, sid, patId, seq, nextStateJson, nextStatus, Math.Max(session.SurfaceRev, nextSurfaceRev), nowIso, ct)
            .ConfigureAwait(false);

        return new UiEventApplyResult(UiEventSeqOutcome.Applied, seq + 1, seq, nextStateJson, nextStatus);
    }

    private static async Task<string?> ReadRecordedEventShaAsync(
        SqliteConnection conn,
        string sid,
        int seq,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload_sha256_hex FROM ui_session_events WHERE ui_session_id = $sid AND seq = $seq;";
        cmd.Parameters.AddWithValue("$sid", sid);
        cmd.Parameters.AddWithValue("$seq", seq);
        object? val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return val as string;
    }

    private static async Task InsertSessionEventRowAsync(
        SqliteConnection conn,
        string sid,
        string patId,
        int seq,
        string payloadShaHex,
        string eventKind,
        string nowIso,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ui_session_events (
                ui_session_id, patient_id, seq, payload_sha256_hex, event_kind, processed_at_utc
            ) VALUES (
                $sid, $pat_id, $seq, $sha, $kind, $now
            );
            """;
        cmd.Parameters.AddWithValue("$sid", sid);
        cmd.Parameters.AddWithValue("$pat_id", patId);
        cmd.Parameters.AddWithValue("$seq", seq);
        cmd.Parameters.AddWithValue("$sha", payloadShaHex);
        cmd.Parameters.AddWithValue("$kind", eventKind);
        cmd.Parameters.AddWithValue("$now", nowIso);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task UpdateSessionStateAndSeqAsync(
        SqliteConnection conn,
        string sid,
        string patId,
        int seq,
        string stateJson,
        UiSessionStatus status,
        int surfaceRev,
        string nowIso,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ui_sessions
            SET last_processed_seq = $seq,
                current_state_json = $state,
                status = $status,
                surface_rev = $rev,
                updated_at_utc = $now
            WHERE ui_session_id = $sid AND patient_id = $pat_id;
            """;
        cmd.Parameters.AddWithValue("$seq", seq);
        cmd.Parameters.AddWithValue("$state", stateJson);
        cmd.Parameters.AddWithValue("$status", SqliteValueCodec.ToWireEnum(status));
        cmd.Parameters.AddWithValue("$rev", surfaceRev);
        cmd.Parameters.AddWithValue("$now", nowIso);
        cmd.Parameters.AddWithValue("$sid", sid);
        cmd.Parameters.AddWithValue("$pat_id", patId);
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertSessionRowAsync(
        SqliteConnection conn,
        CreateUiSessionRequest req,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ui_sessions (
                ui_session_id, patient_id, parent_job_id, bound_extraction_id, bound_routine_id,
                telegram_chat_id, message_thread_id, authenticating_bot_user_id, topic_purpose,
                mode, primary_kind, mailbox_id, boot_key_b64, surface_rev,
                surface_spec_json, current_state_json, telegram_message_id,
                last_processed_seq, last_published_relay_epoch, status,
                created_at_utc, expires_at_utc, updated_at_utc
            ) VALUES (
                $sid, $pat_id, $job_id, $ext_id, $routine_id,
                $chat_id, $thread_id, $bot_id, $purpose,
                $mode, $kind, $mailbox_id, $boot_key, 1,
                $spec_json, $state_json, NULL,
                0, NULL, $status,
                $created_at, $expires_at, $created_at
            );
            """;
        cmd.Parameters.AddWithValue("$sid", VaultKeyManager.ValidateAndFormatUuidV7(req.UiSessionId, nameof(req)));
        cmd.Parameters.AddWithValue("$pat_id", VaultKeyManager.ValidateAndFormatUuidV7(req.PatientId, nameof(req)));
        cmd.Parameters.AddWithValue("$job_id", SqliteValueCodec.FormatNullableGuid(req.ParentJobId));
        cmd.Parameters.AddWithValue("$ext_id", SqliteValueCodec.FormatNullableGuid(req.BoundExtractionId));
        cmd.Parameters.AddWithValue("$routine_id", SqliteValueCodec.FormatNullableGuid(req.BoundRoutineId));
        cmd.Parameters.AddWithValue("$chat_id", req.TelegramChatId);
        cmd.Parameters.AddWithValue("$thread_id", req.MessageThreadId);
        cmd.Parameters.AddWithValue("$bot_id", req.AuthenticatingBotUserId);
        cmd.Parameters.AddWithValue("$purpose", SqliteValueCodec.ToWireEnum(req.TopicPurpose));
        cmd.Parameters.AddWithValue("$mode", SqliteValueCodec.ToWireEnum(req.Mode));
        cmd.Parameters.AddWithValue("$kind", SqliteValueCodec.ToWireEnum(req.PrimaryKind));
        cmd.Parameters.AddWithValue("$mailbox_id", req.MailboxId);
        cmd.Parameters.AddWithValue("$boot_key", req.BootKeyB64);
        cmd.Parameters.AddWithValue("$spec_json", req.SurfaceSpecJson);
        cmd.Parameters.AddWithValue("$state_json", req.CurrentStateJson);
        cmd.Parameters.AddWithValue("$status", SqliteValueCodec.ToWireEnum(req.InitialStatus));
        cmd.Parameters.AddWithValue("$created_at", SqliteValueCodec.FormatUtc(req.CreatedAtUtc));
        cmd.Parameters.AddWithValue("$expires_at", SqliteValueCodec.FormatUtc(req.ExpiresAtUtc));
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<UiSessionRecord?> ReadSessionByIdInternalAsync(
        SqliteConnection conn,
        Guid uiSessionId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = SelectSessionColumnsSql + " WHERE ui_session_id = $sid;";
        cmd.Parameters.AddWithValue("$sid", VaultKeyManager.ValidateAndFormatUuidV7(uiSessionId, nameof(uiSessionId)));
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapSessionRecord(reader) : null;
        }
    }

    private static async Task<List<UiSessionRecord>> ReadSessionListAsync(SqliteCommand cmd, CancellationToken ct)
    {
        List<UiSessionRecord> rows = [];
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(MapSessionRecord(reader));
            }
        }

        return rows;
    }

    private static async Task<List<string>> ReadAllMailboxIdsAsync(SqliteConnection conn, CancellationToken ct)
    {
        List<string> ids = [];
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT mailbox_id FROM ui_sessions;";
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ids.Add(reader.GetString(0));
            }
        }

        return ids;
    }

    private static UiSessionRecord MapSessionRecord(SqliteDataReader reader) =>
        new(
            UiSessionId: Guid.ParseExact(reader.GetString(0), "D"),
            PatientId: Guid.ParseExact(reader.GetString(1), "D"),
            ParentJobId: SqliteValueCodec.ReadNullableGuid(reader, 2),
            BoundExtractionId: SqliteValueCodec.ReadNullableGuid(reader, 3),
            BoundRoutineId: SqliteValueCodec.ReadNullableGuid(reader, 4),
            TelegramChatId: reader.GetInt64(5),
            MessageThreadId: reader.GetInt32(6),
            AuthenticatingBotUserId: reader.GetInt64(7),
            TopicPurpose: SqliteValueCodec.ParseWireEnum<TopicPurpose>(reader.GetString(8)),
            Mode: SqliteValueCodec.ParseWireEnum<UiSurfaceMode>(reader.GetString(9)),
            PrimaryKind: SqliteValueCodec.ParseWireEnum<UiPrimaryKind>(reader.GetString(10)),
            MailboxId: reader.GetString(11),
            BootKeyB64: reader.GetString(12),
            SurfaceRev: reader.GetInt32(13),
            SurfaceSpecJson: reader.GetString(14),
            CurrentStateJson: reader.GetString(15),
            TelegramMessageId: SqliteValueCodec.ReadNullableInt32(reader, 16),
            LastProcessedSeq: reader.GetInt32(17),
            LastPublishedRelayEpoch: SqliteValueCodec.ReadNullableString(reader, 18),
            Status: SqliteValueCodec.ParseWireEnum<UiSessionStatus>(reader.GetString(19)),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(20)),
            ExpiresAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(21)),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(22)));

    private static PatientIntakeSubmissionRecord MapIntakeSubmission(SqliteDataReader reader)
    {
        string rawJson = reader.GetString(4);
        ValidatedIntakePayloadDto payload = JsonSerializer.Deserialize<ValidatedIntakePayloadDto>(rawJson)
            ?? new ValidatedIntakePayloadDto([], []);
        return new PatientIntakeSubmissionRecord(
            SubmissionId: Guid.ParseExact(reader.GetString(0), "D"),
            PatientId: Guid.ParseExact(reader.GetString(1), "D"),
            UiSessionId: SqliteValueCodec.ReadNullableGuid(reader, 2),
            SourceChannel: SqliteValueCodec.ParseWireEnum<IntakeSubmissionSourceChannel>(reader.GetString(3)),
            Payload: payload,
            ValidatedAnswersJson: rawJson,
            SubmittedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(5)));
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

    private static async Task BeginImmediateTransactionAsync(SqliteConnection conn, CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "BEGIN IMMEDIATE;";
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task CommitRawTransactionAsync(SqliteConnection conn, CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "COMMIT;";
        _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort rollback after faulted BEGIN IMMEDIATE.")]
    private static async Task TryRollbackRawTransactionAsync(SqliteConnection conn)
    {
        try
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "ROLLBACK;";
            _ = await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Connection disposal also cleans up uncommitted transactions.
        }
    }
}
