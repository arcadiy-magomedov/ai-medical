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
/// SQLCipher repository managing <c>ui_sessions</c> and <c>patient_intake_submissions</c> for the <c>$0/month</c> pure static
/// Telegram Mini App architecture (<c>SPEC-13</c>), enforcing constant-time per-session <c>session_nonce</c> anti-forgery checks,
/// strict patient/compartment binding, and single-winner <c>BEGIN IMMEDIATE</c> Compare-and-Swap resolution.
/// </summary>
public sealed class SqliteUiSessionRepository
{
    private const string SelectSessionColumnsSql = """
        SELECT ui_session_id, patient_id, parent_job_id, bound_extraction_id, bound_routine_id,
               telegram_chat_id, message_thread_id, topic_purpose,
               mode, primary_kind, session_nonce,
               surface_spec_json, current_state_json, telegram_message_id, status,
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
    /// Atomically transitions all open <c>ui_sessions</c> in <paramref name="userId"/>'s vault to <c>revoked</c>.
    /// </summary>
    /// <param name="userId">Account UUIDv7.</param>
    /// <param name="nowUtc">Revocation UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number of revoked session rows.</returns>
    public async Task<int> RevokeAllUserSessionsAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string vaultDb = _connectionFactory.KeyManager.GetUserMedicalDatabasePath(userId);
        if (!File.Exists(vaultDb))
        {
            return 0;
        }

        AccountRecord? account = await _controlPlane.GetAccountByIdAsync(userId, ct).ConfigureAwait(false);
        if (account is null)
        {
            return 0;
        }

        SqliteConnection conn = await _connectionFactory
            .OpenMedicalVaultConnectionAsync(userId, account.VaultKdfSalt, ct)
            .ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand revokeCmd = conn.CreateCommand();
            revokeCmd.CommandText = """
                UPDATE ui_sessions
                SET status = 'revoked',
                    updated_at_utc = $now
                WHERE status IN ('awaiting_submission', 'active', 'safety_held');
                """;
            revokeCmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(nowUtc));
            return await revokeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Evaluates <c>(ui_session_id, session_nonce, patient_id, telegram_chat_id, topic_purpose, status, expires_at_utc)</c>
    /// against an inbound <c>Message.WebAppData</c> submission without mutating the row.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Verifies all 6 SPEC-13 WebAppData anti-forgery and compartment bindings.")]
    public async Task<(WebAppSessionClaimOutcome Outcome, UiSessionRecord? Session)> VerifyWebAppSessionAsync(
        Guid userId,
        Guid expectedPatientId,
        Guid uiSessionId,
        string candidateNonce,
        long expectedChatId,
        TopicPurpose expectedPurpose,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            UiSessionRecord? existing = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
            WebAppSessionClaimOutcome check = EvaluateSessionGuards(
                existing, expectedPatientId, candidateNonce, expectedChatId, expectedPurpose, nowUtc);
            return (check, existing);
        }
    }

    /// <summary>
    /// Atomically verifies <c>session_nonce</c>, patient, chat, <see cref="TopicPurpose"/>, and expiry under <c>BEGIN IMMEDIATE</c>,
    /// transitioning an <c>active</c> <c>display_and_track</c> session to <paramref name="nextStatus"/> and preventing replays.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Atomic BEGIN IMMEDIATE CAS enforcing all SPEC-13 WebAppData anti-forgery bindings.")]
    public async Task<(WebAppSessionClaimOutcome Outcome, UiSessionRecord? UpdatedSession)> TryVerifyAndTransitionWebAppSessionAsync(
        Guid userId,
        Guid expectedPatientId,
        Guid uiSessionId,
        string candidateNonce,
        long expectedChatId,
        TopicPurpose expectedPurpose,
        UiSessionStatus nextStatus,
        string nextStateJson,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SqliteValueCodec.EnsureJsonObject(nextStateJson, nameof(nextStateJson));
        string patId = VaultKeyManager.ValidateAndFormatUuidV7(expectedPatientId, nameof(expectedPatientId));
        string sid = VaultKeyManager.ValidateAndFormatUuidV7(uiSessionId, nameof(uiSessionId));

        SqliteConnection conn = await OpenMigratedVaultAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            await BeginImmediateTransactionAsync(conn, ct).ConfigureAwait(false);
            bool committed = false;
            try
            {
                (WebAppSessionClaimOutcome outcome, UiSessionRecord? updated) = await ExecuteWebAppTransitionCoreAsync(
                    conn, uiSessionId, expectedPatientId, patId, sid, candidateNonce, expectedChatId, expectedPurpose, nextStatus, nextStateJson, nowUtc, ct)
                    .ConfigureAwait(false);
                await CommitRawTransactionAsync(conn, ct).ConfigureAwait(false);
                committed = true;
                return (outcome, updated);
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
    /// Executes the single-winner <c>BEGIN IMMEDIATE</c> Compare-and-Swap across Mini App <c>WebApp.sendData</c>, chat fallback, <c>Stop</c>, and expiry (<c>SPEC-13</c>).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Single-winner intake CAS supporting optional WebAppData session_nonce and route checks.")]
    public async Task<IntakeResolutionResult> TryResolveIntakeSessionAtomicallyAsync(
        Guid userId,
        Guid patientId,
        Guid uiSessionId,
        UiSessionStatus terminalStatus,
        IntakeSubmissionSourceChannel? sourceChannel,
        ValidatedIntakePayloadDto? validatedPayload,
        DateTimeOffset nowUtc,
        CancellationToken ct,
        string? requiredSessionNonce = null,
        long? requiredChatId = null,
        TopicPurpose? requiredPurpose = null)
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
                    conn, patientId, uiSessionId, patId, sid, terminalStatus, sourceChannel, validatedPayload,
                    requiredSessionNonce, requiredChatId, requiredPurpose, nowUtc, ct)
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal intake CAS core helper.")]
    private static async Task<IntakeResolutionResult> ExecuteIntakeCasCoreAsync(
        SqliteConnection conn,
        Guid patientId,
        Guid uiSessionId,
        string patId,
        string sid,
        UiSessionStatus terminalStatus,
        IntakeSubmissionSourceChannel? sourceChannel,
        ValidatedIntakePayloadDto? validatedPayload,
        string? requiredSessionNonce,
        long? requiredChatId,
        TopicPurpose? requiredPurpose,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSessionRecord? existing = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
        if (existing is null || existing.PatientId != patientId)
        {
            return new IntakeResolutionResult(IntakeCasOutcome.NotFound, null, null);
        }

        if ((requiredChatId is long rc && existing.TelegramChatId != rc)
            || (requiredPurpose is TopicPurpose rp && existing.TopicPurpose != rp)
            || (requiredSessionNonce is not null && !ConstantTimeNonceEquals(existing.SessionNonce, requiredSessionNonce)))
        {
            return new IntakeResolutionResult(IntakeCasOutcome.NotFound, null, null);
        }

        if (terminalStatus is UiSessionStatus.Completed or UiSessionStatus.SupersededByChat && nowUtc > existing.ExpiresAtUtc)
        {
            return new IntakeResolutionResult(IntakeCasOutcome.AlreadyResolved, existing, null);
        }

        string nowIso = SqliteValueCodec.FormatUtc(nowUtc);
        string answersJson = validatedPayload is null ? "{}" : JsonSerializer.Serialize(validatedPayload);

        int updatedRows = await ExecuteCasSessionUpdateSqlAsync(conn, sid, patId, terminalStatus, answersJson, nowIso, ct)
            .ConfigureAwait(false);
        if (updatedRows != 1)
        {
            UiSessionRecord? reloadedLoser = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
            return new IntakeResolutionResult(IntakeCasOutcome.AlreadyResolved, reloadedLoser, null);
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
        string nowIso,
        CancellationToken ct)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ui_sessions
            SET status = $terminal_status,
                current_state_json = $winning_payload_json,
                updated_at_utc = $now_utc
            WHERE ui_session_id = $ui_session_id
              AND patient_id = $patient_id
              AND status = 'awaiting_submission';
            """;
        cmd.Parameters.AddWithValue("$terminal_status", SqliteValueCodec.ToWireEnum(terminalStatus));
        cmd.Parameters.AddWithValue("$winning_payload_json", winningStateJson);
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal WebAppData transition CAS helper.")]
    private static async Task<(WebAppSessionClaimOutcome Outcome, UiSessionRecord? Updated)> ExecuteWebAppTransitionCoreAsync(
        SqliteConnection conn,
        Guid uiSessionId,
        Guid expectedPatientId,
        string patId,
        string sid,
        string candidateNonce,
        long expectedChatId,
        TopicPurpose expectedPurpose,
        UiSessionStatus nextStatus,
        string nextStateJson,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSessionRecord? existing = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
        WebAppSessionClaimOutcome guard = EvaluateSessionGuards(
            existing, expectedPatientId, candidateNonce, expectedChatId, expectedPurpose, nowUtc);
        if (guard != WebAppSessionClaimOutcome.Accepted)
        {
            return (guard, existing);
        }

        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ui_sessions
            SET status = $next_status,
                current_state_json = $state_json,
                updated_at_utc = $now_utc
            WHERE ui_session_id = $sid
              AND patient_id = $pat_id
              AND status IN ('awaiting_submission', 'active');
            """;
        cmd.Parameters.AddWithValue("$next_status", SqliteValueCodec.ToWireEnum(nextStatus));
        cmd.Parameters.AddWithValue("$state_json", nextStateJson);
        cmd.Parameters.AddWithValue("$now_utc", SqliteValueCodec.FormatUtc(nowUtc));
        cmd.Parameters.AddWithValue("$sid", sid);
        cmd.Parameters.AddWithValue("$pat_id", patId);

        int changed = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        UiSessionRecord? reloaded = await ReadSessionByIdInternalAsync(conn, uiSessionId, ct).ConfigureAwait(false);
        return changed == 1
            ? (WebAppSessionClaimOutcome.Accepted, reloaded)
            : (WebAppSessionClaimOutcome.ExpiredOrAlreadyResolved, reloaded);
    }

    private static WebAppSessionClaimOutcome EvaluateSessionGuards(
        UiSessionRecord? existing,
        Guid expectedPatientId,
        string candidateNonce,
        long expectedChatId,
        TopicPurpose expectedPurpose,
        DateTimeOffset nowUtc)
    {
        if (existing is null)
        {
            return WebAppSessionClaimOutcome.NotFound;
        }

        if (!ConstantTimeNonceEquals(existing.SessionNonce, candidateNonce))
        {
            return WebAppSessionClaimOutcome.InvalidNonce;
        }

        if (existing.PatientId != expectedPatientId
            || existing.TelegramChatId != expectedChatId
            || existing.TopicPurpose != expectedPurpose)
        {
            return WebAppSessionClaimOutcome.WrongPatientOrCompartment;
        }

        if (existing.Status is not (UiSessionStatus.AwaitingSubmission or UiSessionStatus.Active)
            || nowUtc > existing.ExpiresAtUtc)
        {
            return WebAppSessionClaimOutcome.ExpiredOrAlreadyResolved;
        }

        return WebAppSessionClaimOutcome.Accepted;
    }

    private static bool ConstantTimeNonceEquals(string expected, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        byte[] a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        byte[] b = SHA256.HashData(Encoding.UTF8.GetBytes(candidate.Trim()));
        return CryptographicOperations.FixedTimeEquals(a, b);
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
                telegram_chat_id, message_thread_id, topic_purpose,
                mode, primary_kind, session_nonce,
                surface_spec_json, current_state_json, telegram_message_id, status,
                created_at_utc, expires_at_utc, updated_at_utc
            ) VALUES (
                $sid, $pat_id, $job_id, $ext_id, $routine_id,
                $chat_id, $thread_id, $purpose,
                $mode, $kind, $nonce,
                $spec_json, $state_json, NULL, $status,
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
        cmd.Parameters.AddWithValue("$purpose", SqliteValueCodec.ToWireEnum(req.TopicPurpose));
        cmd.Parameters.AddWithValue("$mode", SqliteValueCodec.ToWireEnum(req.Mode));
        cmd.Parameters.AddWithValue("$kind", SqliteValueCodec.ToWireEnum(req.PrimaryKind));
        cmd.Parameters.AddWithValue("$nonce", req.SessionNonce);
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

    private static UiSessionRecord MapSessionRecord(SqliteDataReader reader) =>
        new(
            UiSessionId: Guid.ParseExact(reader.GetString(0), "D"),
            PatientId: Guid.ParseExact(reader.GetString(1), "D"),
            ParentJobId: SqliteValueCodec.ReadNullableGuid(reader, 2),
            BoundExtractionId: SqliteValueCodec.ReadNullableGuid(reader, 3),
            BoundRoutineId: SqliteValueCodec.ReadNullableGuid(reader, 4),
            TelegramChatId: reader.GetInt64(5),
            MessageThreadId: reader.GetInt32(6),
            TopicPurpose: SqliteValueCodec.ParseWireEnum<TopicPurpose>(reader.GetString(7)),
            Mode: SqliteValueCodec.ParseWireEnum<UiSurfaceMode>(reader.GetString(8)),
            PrimaryKind: SqliteValueCodec.ParseWireEnum<UiPrimaryKind>(reader.GetString(9)),
            SessionNonce: reader.GetString(10),
            SurfaceSpecJson: reader.GetString(11),
            CurrentStateJson: reader.GetString(12),
            TelegramMessageId: SqliteValueCodec.ReadNullableInt32(reader, 13),
            Status: SqliteValueCodec.ParseWireEnum<UiSessionStatus>(reader.GetString(14)),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(15)),
            ExpiresAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(16)),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(17)));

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
