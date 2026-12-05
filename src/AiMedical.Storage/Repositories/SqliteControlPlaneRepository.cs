using System.Security.Cryptography;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Internal;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// SQLCipher-backed implementation of <see cref="IControlPlaneRepository"/> over <c>{DataRoot}/control.db</c>,
/// enforcing constant-time 32-byte SHA-256 invite verification, atomic single-use redemption, silent group-leaked token burning,
/// purpose-isolated topic routing, update deduplication, and append-only security auditing.
/// </summary>
public sealed partial class SqliteControlPlaneRepository : IControlPlaneRepository
{
    private const string IncrementRevisionSql = """
        UPDATE control_state
        SET allowlist_revision = allowlist_revision + 1
        WHERE singleton_id = 1;
        """;

    private const string SelectAccountsAllSql = """
        SELECT user_id, display_name, vault_kdf_salt, status, preferred_lang_tag,
               created_at_utc, activated_at_utc, updated_at_utc, revoked_at_utc, revocation_reason
        FROM accounts
        ORDER BY created_at_utc ASC, user_id ASC;
        """;

    private const string SelectAccountsFilteredSql = """
        SELECT user_id, display_name, vault_kdf_salt, status, preferred_lang_tag,
               created_at_utc, activated_at_utc, updated_at_utc, revoked_at_utc, revocation_reason
        FROM accounts
        WHERE status = $status
        ORDER BY created_at_utc ASC, user_id ASC;
        """;

    private const string SelectAccountByIdSql = """
        SELECT user_id, display_name, vault_kdf_salt, status, preferred_lang_tag,
               created_at_utc, activated_at_utc, updated_at_utc, revoked_at_utc, revocation_reason
        FROM accounts
        WHERE user_id = $user_id;
        """;

    private const string SelectAllInvitesSql = """
        SELECT invite_id, user_id, token_sha256, invite_state, revocation_reason,
               created_at_utc, expires_at_utc, redeemed_at_utc,
               redeemed_by_telegram_user_id, redeemed_telegram_chat_id, revoked_at_utc
        FROM onboarding_invites
        ORDER BY created_at_utc DESC;
        """;

    private const string SelectActiveRouteByThreadSql = """
        SELECT route_id, user_id, telegram_chat_id, message_thread_id,
               patient_id, topic_purpose, route_status, created_at_utc, updated_at_utc
        FROM topic_patient_routes
        WHERE telegram_chat_id = $chat_id
          AND message_thread_id = $thread_id
          AND route_status = 'active';
        """;

    private const string SelectRoutesByUserSql = """
        SELECT route_id, user_id, telegram_chat_id, message_thread_id,
               patient_id, topic_purpose, route_status, created_at_utc, updated_at_utc
        FROM topic_patient_routes
        WHERE user_id = $user_id
        ORDER BY message_thread_id ASC, created_at_utc ASC;
        """;

    private const string SelectRouteByPatientPurposeSql = """
        SELECT route_id, user_id, telegram_chat_id, message_thread_id,
               patient_id, topic_purpose, route_status, created_at_utc, updated_at_utc
        FROM topic_patient_routes
        WHERE user_id = $user_id
          AND patient_id = $patient_id
          AND topic_purpose = $purpose;
        """;

    private static readonly string[] _sqliteSidecarSuffixes = ["", "-wal", "-shm", "-journal"];

    private readonly SqlCipherConnectionFactory _connectionFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteControlPlaneRepository"/> class.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory bound to <c>{DataRoot}</c>.</param>
    public SqliteControlPlaneRepository(SqlCipherConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<long> GetAllowlistRevisionAsync(CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT allowlist_revision FROM control_state WHERE singleton_id = 1;";
            object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return result is long revision ? revision : 1L;
        }
    }

    /// <inheritdoc />
    public async Task<(AccountRecord Account, OnboardingInviteRecord Invite)> CreateAccountWithInviteAsync(
        CreateAccountRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        (string canonicalUserId, string canonicalInviteId, string displayName, string preferredLang) = ValidateCreateAccountRequest(request);
        DateTimeOffset expiresAtUtc = request.CreatedAtUtc.AddMinutes(request.TtlMinutes);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await InsertNewAccountRowAsync(connection, sqliteTx, canonicalUserId, displayName, preferredLang, request, ct).ConfigureAwait(false);
                await InsertInviteRowAsync(
                    connection,
                    sqliteTx,
                    canonicalInviteId,
                    canonicalUserId,
                    request.TokenSha256,
                    request.CreatedAtUtc,
                    expiresAtUtc,
                    ct).ConfigureAwait(false);

                await IncrementRevisionAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                await InsertAuditEventInternalAsync(
                    connection,
                    sqliteTx,
                    new NewSecurityAuditEvent(
                        OccurredAtUtc: request.CreatedAtUtc,
                        EventType: SecurityAuditEventType.AccountProvisioned,
                        Outcome: SecurityAuditOutcome.Allowed,
                        ActorKind: SecurityAuditActorKind.CliAdmin,
                        UserId: request.UserId,
                        DetailsJson: "{\"action\":\"create_account_with_invite\"}"),
                    ct).ConfigureAwait(false);

                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }

            _connectionFactory.KeyManager.ClearStagedAccountSalt(request.UserId);
            await _connectionFactory.RekeyMedicalVaultIfLegacyAsync(request.UserId, request.VaultKdfSalt, ct).ConfigureAwait(false);
            return BuildCreatedAccountAndInviteTuple(request, displayName, preferredLang, expiresAtUtc);
        }
    }

    private static (string CanonicalUserId, string CanonicalInviteId, string DisplayName, string PreferredLang) ValidateCreateAccountRequest(
        CreateAccountRequest request)
    {
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(request.UserId, nameof(request));
        string canonicalInviteId = VaultKeyManager.ValidateAndFormatUuidV7(request.InviteId, nameof(request));
        AccountRecord.ValidateSalt(request.VaultKdfSalt);
        OnboardingInviteRecord.ValidateTokenSha256(request.TokenSha256);
        OnboardingInviteRecord.ValidateTtlMinutes(request.TtlMinutes);

        string displayName = request.DisplayName?.Trim() ?? string.Empty;
        if (displayName.Length is < 1 or > 120)
        {
            throw new ArgumentException("Account DisplayName must be between 1 and 120 characters.", nameof(request));
        }

        string preferredLang = string.IsNullOrWhiteSpace(request.PreferredLanguageTag)
            ? "en"
            : request.PreferredLanguageTag.Trim();
        return (canonicalUserId, canonicalInviteId, displayName, preferredLang);
    }

    private static async Task InsertNewAccountRowAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalUserId,
        string displayName,
        string preferredLang,
        CreateAccountRequest request,
        CancellationToken ct)
    {
        string createdAtIso = SqliteValueCodec.FormatUtc(request.CreatedAtUtc);
        using SqliteCommand accountCmd = connection.CreateCommand();
        accountCmd.Transaction = transaction;
        accountCmd.CommandText = """
            INSERT INTO accounts (
                user_id, display_name, vault_kdf_salt, status, preferred_lang_tag,
                created_at_utc, activated_at_utc, updated_at_utc, revoked_at_utc, revocation_reason
            ) VALUES (
                $user_id, $display_name, $salt, 'pending_onboarding', $lang,
                $created_at, NULL, $created_at, NULL, NULL
            );
            """;
        accountCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        accountCmd.Parameters.AddWithValue("$display_name", displayName);
        accountCmd.Parameters.AddWithValue("$salt", request.VaultKdfSalt.ToArray());
        accountCmd.Parameters.AddWithValue("$lang", preferredLang);
        accountCmd.Parameters.AddWithValue("$created_at", createdAtIso);
        await accountCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertInviteRowAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalInviteId,
        string canonicalUserId,
        ReadOnlyMemory<byte> tokenSha256,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        CancellationToken ct)
    {
        using SqliteCommand inviteCmd = connection.CreateCommand();
        inviteCmd.Transaction = transaction;
        inviteCmd.CommandText = """
            INSERT INTO onboarding_invites (
                invite_id, user_id, token_sha256, invite_state, revocation_reason,
                created_at_utc, expires_at_utc, redeemed_at_utc,
                redeemed_by_telegram_user_id, redeemed_telegram_chat_id, revoked_at_utc
            ) VALUES (
                $invite_id, $user_id, $token_sha256, 'pending', NULL,
                $created_at, $expires_at, NULL, NULL, NULL, NULL
            );
            """;
        inviteCmd.Parameters.AddWithValue("$invite_id", canonicalInviteId);
        inviteCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        inviteCmd.Parameters.AddWithValue("$token_sha256", tokenSha256.ToArray());
        inviteCmd.Parameters.AddWithValue("$created_at", SqliteValueCodec.FormatUtc(createdAtUtc));
        inviteCmd.Parameters.AddWithValue("$expires_at", SqliteValueCodec.FormatUtc(expiresAtUtc));
        await inviteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static (AccountRecord Account, OnboardingInviteRecord Invite) BuildCreatedAccountAndInviteTuple(
        CreateAccountRequest request,
        string displayName,
        string preferredLang,
        DateTimeOffset expiresAtUtc)
    {
        AccountRecord account = new(
            UserId: request.UserId,
            DisplayName: displayName,
            VaultKdfSalt: request.VaultKdfSalt.ToArray(),
            Status: AccountStatus.PendingOnboarding,
            PreferredLanguageTag: preferredLang,
            CreatedAtUtc: request.CreatedAtUtc,
            ActivatedAtUtc: null,
            UpdatedAtUtc: request.CreatedAtUtc,
            RevokedAtUtc: null,
            RevocationReason: null);

        OnboardingInviteRecord invite = new(
            InviteId: request.InviteId,
            UserId: request.UserId,
            TokenSha256: request.TokenSha256.ToArray(),
            State: OnboardingInviteState.Pending,
            RevocationReason: null,
            CreatedAtUtc: request.CreatedAtUtc,
            ExpiresAtUtc: expiresAtUtc,
            RedeemedAtUtc: null,
            RedeemedByTelegramUserId: null,
            RedeemedTelegramChatId: null,
            RevokedAtUtc: null);

        return (account, invite);
    }

    /// <inheritdoc />
    public async Task<AccountRecord?> GetAccountByIdAsync(Guid userId, CancellationToken ct)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await ReadAccountByIdInternalAsync(connection, transaction: null, userId, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AccountRecord>> ListAccountsAsync(AccountStatus? statusFilter, CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            if (statusFilter.HasValue)
            {
                cmd.CommandText = SelectAccountsFilteredSql;
                cmd.Parameters.AddWithValue("$status", SqliteValueCodec.ToWireEnum(statusFilter.Value));
            }
            else
            {
                cmd.CommandText = SelectAccountsAllSql;
            }

            List<AccountRecord> results = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    results.Add(MapAccount(reader));
                }
            }

            return results;
        }
    }

    /// <inheritdoc />
    public async Task<(AccountRecord Account, TopicPatientRouteRecord GeneralRoute)> ActivateAccountOnboardingAsync(
        ActivateAccountOnboardingRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(request.UserId, nameof(request));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(request.SelfPatientId, nameof(request));
        string canonicalRouteId = VaultKeyManager.ValidateAndFormatUuidV7(request.GeneralRouteId, nameof(request));
        if (request.TelegramChatId <= 0 || string.IsNullOrWhiteSpace(request.PreferredLanguageTag))
        {
            throw new ArgumentException("TelegramChatId must be positive and PreferredLanguageTag must not be blank.", nameof(request));
        }

        TopicPatientRouteRecord.ValidateThreadAssignment(
            request.ClinicalMessageThreadId,
            TopicPurpose.Clinical,
            PatientRelationship.Self);

        string activatedAtIso = SqliteValueCodec.FormatUtc(request.ActivatedAtUtc);
        string preferredLang = request.PreferredLanguageTag.Trim();

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await ActivateAccountAndBindGeneralRouteSqlAsync(
                    connection,
                    sqliteTx,
                    request,
                    canonicalUserId,
                    canonicalPatientId,
                    canonicalRouteId,
                    preferredLang,
                    activatedAtIso,
                    ct).ConfigureAwait(false);

                AccountRecord updatedAccount = await ReadAccountByIdInternalAsync(connection, sqliteTx, request.UserId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Activated account could not be reloaded.");
                TopicPatientRouteRecord generalRoute = await ReadRouteByPatientAndPurposeInternalAsync(
                    connection,
                    sqliteTx,
                    request.UserId,
                    request.SelfPatientId,
                    TopicPurpose.Clinical,
                    ct).ConfigureAwait(false) ?? throw new InvalidOperationException("General clinical route could not be reloaded.");

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return (updatedAccount, generalRoute);
            }
        }
    }

    private static async Task ActivateAccountAndBindGeneralRouteSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ActivateAccountOnboardingRequest request,
        string canonicalUserId,
        string canonicalPatientId,
        string canonicalRouteId,
        string preferredLang,
        string activatedAtIso,
        CancellationToken ct)
    {
        AccountRecord existing = await ReadAccountByIdInternalAsync(connection, transaction, request.UserId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Account '{canonicalUserId}' was not found in control.db.");

        if (existing.Status is AccountStatus.Suspended or AccountStatus.Revoked)
        {
            throw new InvalidOperationException($"Account '{canonicalUserId}' in status '{existing.Status}' cannot be activated.");
        }

        using (SqliteCommand updateCmd = connection.CreateCommand())
        {
            updateCmd.Transaction = transaction;
            updateCmd.CommandText = """
                UPDATE accounts
                SET status = 'active',
                    preferred_lang_tag = $lang,
                    activated_at_utc = coalesce(activated_at_utc, $now),
                    updated_at_utc = $now
                WHERE user_id = $user_id;
                """;
            updateCmd.Parameters.AddWithValue("$lang", preferredLang);
            updateCmd.Parameters.AddWithValue("$now", activatedAtIso);
            updateCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await ExecuteTopicRouteUpsertSqlAsync(
            connection,
            transaction,
            canonicalRouteId,
            canonicalUserId,
            request.TelegramChatId,
            messageThreadId: request.ClinicalMessageThreadId,
            canonicalPatientId,
            wirePurpose: "clinical",
            activatedAtIso,
            ct).ConfigureAwait(false);

        await IncrementRevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        await InsertAuditEventInternalAsync(
            connection,
            transaction,
            new NewSecurityAuditEvent(
                OccurredAtUtc: request.ActivatedAtUtc,
                EventType: SecurityAuditEventType.OnboardingCompleted,
                Outcome: SecurityAuditOutcome.Allowed,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: request.UserId,
                TelegramChatId: request.TelegramChatId,
                MessageThreadId: request.ClinicalMessageThreadId,
                PatientId: request.SelfPatientId),
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AccountRecord> UpdateAccountStatusAsync(
        Guid userId,
        AccountStatus newStatus,
        string? reason,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string nowIso = SqliteValueCodec.FormatUtc(updatedAtUtc);
        string? trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                AccountRecord existing = await ReadAccountByIdInternalAsync(connection, sqliteTx, userId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Account '{canonicalUserId}' was not found.");

                if (newStatus == AccountStatus.Revoked)
                {
                    await RevokeAccountCascadeSqlAsync(connection, sqliteTx, canonicalUserId, nowIso, trimmedReason, ct).ConfigureAwait(false);
                }
                else
                {
                    await ApplyNonRevokedStatusUpdateSqlAsync(connection, sqliteTx, existing, canonicalUserId, newStatus, updatedAtUtc, nowIso, ct).ConfigureAwait(false);
                }

                await IncrementRevisionAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                await InsertAuditEventInternalAsync(
                    connection,
                    sqliteTx,
                    new NewSecurityAuditEvent(
                        OccurredAtUtc: updatedAtUtc,
                        EventType: SecurityAuditEventType.AccountStatusChanged,
                        Outcome: SecurityAuditOutcome.Allowed,
                        ActorKind: SecurityAuditActorKind.CliAdmin,
                        UserId: userId,
                        DetailsJson: $"{{\"new_status\":\"{SqliteValueCodec.ToWireEnum(newStatus)}\"}}"),
                    ct).ConfigureAwait(false);

                AccountRecord updated = await ReadAccountByIdInternalAsync(connection, sqliteTx, userId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Updated account could not be reloaded.");
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                if (newStatus == AccountStatus.Revoked)
                {
                    _connectionFactory.KeyManager.ClearStagedAccountSalt(userId);
                }

                return updated;
            }
        }
    }

    /// <inheritdoc />
    public async Task<AccountRecord> UpdateAccountPreferredLanguageAsync(
        Guid userId,
        string preferredLanguageTag,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        if (string.IsNullOrWhiteSpace(preferredLanguageTag))
        {
            throw new ArgumentException("PreferredLanguageTag must not be blank.", nameof(preferredLanguageTag));
        }

        string trimmedLang = preferredLanguageTag.Trim();
        if (trimmedLang.Length is < 2 or > 16)
        {
            throw new ArgumentOutOfRangeException(
                nameof(preferredLanguageTag),
                preferredLanguageTag,
                "PreferredLanguageTag must be between 2 and 16 characters to satisfy control.db.accounts constraints.");
        }

        string nowIso = SqliteValueCodec.FormatUtc(updatedAtUtc);
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                _ = await ReadAccountByIdInternalAsync(connection, sqliteTx, userId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Account '{canonicalUserId}' was not found.");

                using (SqliteCommand updateCmd = connection.CreateCommand())
                {
                    updateCmd.Transaction = sqliteTx;
                    updateCmd.CommandText = """
                        UPDATE accounts
                        SET preferred_lang_tag = $lang,
                            updated_at_utc = $now
                        WHERE user_id = $user_id;
                        """;
                    updateCmd.Parameters.AddWithValue("$lang", trimmedLang);
                    updateCmd.Parameters.AddWithValue("$now", nowIso);
                    updateCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
                    _ = await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                AccountRecord updated = await ReadAccountByIdInternalAsync(connection, sqliteTx, userId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Updated account could not be reloaded.");
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return updated;
            }
        }
    }

    /// <summary>
    /// Cryptographically erases <c>control.db.accounts.vault_kdf_salt</c> for a revoked account and purges
    /// any encrypted <c>medical.db</c> and <c>blobs/*.enc</c> files under <c>{DataRoot}/users/{userId}</c>.
    /// </summary>
    /// <param name="userId">Revoked account UUIDv7 identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous cryptographic erasure and vault purge operation.</returns>
    public async Task PurgeRevokedAccountVaultAsync(Guid userId, CancellationToken ct)
    {
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            AccountRecord existing = await ReadAccountByIdInternalAsync(connection, transaction: null, userId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Account '{canonicalUserId}' was not found.");
            if (existing.Status != AccountStatus.Revoked)
            {
                throw new InvalidOperationException($"Account '{canonicalUserId}' must be in 'revoked' status before purging its vault.");
            }

            using SqliteCommand zeroSaltCmd = connection.CreateCommand();
            zeroSaltCmd.CommandText = "UPDATE accounts SET vault_kdf_salt = $zero_salt WHERE user_id = $user_id;";
            zeroSaltCmd.Parameters.AddWithValue("$zero_salt", new byte[AccountRecord.RequiredSaltLengthBytes]);
            zeroSaltCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            await zeroSaltCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        _connectionFactory.KeyManager.ClearStagedAccountSalt(userId);
        DeleteUserVaultArtifacts(_connectionFactory.KeyManager.GetUserVaultDirectoryPath(userId));
    }

    private static void DeleteUserVaultArtifacts(string userVaultDir)
    {
        if (!Directory.Exists(userVaultDir))
        {
            return;
        }

        string blobsDir = Path.Combine(userVaultDir, "blobs");
        if (Directory.Exists(blobsDir))
        {
            foreach (string blobFile in Directory.EnumerateFiles(blobsDir))
            {
                File.Delete(blobFile);
            }
        }

        string medicalDbBase = Path.Combine(userVaultDir, "medical.db");
        foreach (string suffix in _sqliteSidecarSuffixes)
        {
            string candidate = medicalDbBase + suffix;
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }

    private static async Task RevokeAccountCascadeSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalUserId,
        string nowIso,
        string? trimmedReason,
        CancellationToken ct)
    {
        using (SqliteCommand revokeAccount = connection.CreateCommand())
        {
            revokeAccount.Transaction = transaction;
            revokeAccount.CommandText = """
                UPDATE accounts
                SET status = 'revoked',
                    updated_at_utc = $now,
                    revoked_at_utc = coalesce(revoked_at_utc, $now),
                    revocation_reason = coalesce($reason, revocation_reason, 'revoked_by_admin')
                WHERE user_id = $user_id;
                """;
            revokeAccount.Parameters.AddWithValue("$now", nowIso);
            revokeAccount.Parameters.AddWithValue("$reason", SqliteValueCodec.FormatNullableString(trimmedReason));
            revokeAccount.Parameters.AddWithValue("$user_id", canonicalUserId);
            await revokeAccount.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using (SqliteCommand revokeBindings = connection.CreateCommand())
        {
            revokeBindings.Transaction = transaction;
            revokeBindings.CommandText = """
                UPDATE telegram_bindings
                SET is_active = 0,
                    revoked_at_utc = coalesce(revoked_at_utc, $now)
                WHERE user_id = $user_id AND is_active = 1;
                """;
            revokeBindings.Parameters.AddWithValue("$now", nowIso);
            revokeBindings.Parameters.AddWithValue("$user_id", canonicalUserId);
            await revokeBindings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using (SqliteCommand revokeInvites = connection.CreateCommand())
        {
            revokeInvites.Transaction = transaction;
            revokeInvites.CommandText = """
                UPDATE onboarding_invites
                SET invite_state = 'revoked',
                    revocation_reason = coalesce($reason, 'account_revoked'),
                    revoked_at_utc = $now
                WHERE user_id = $user_id AND invite_state = 'pending';
                """;
            revokeInvites.Parameters.AddWithValue("$reason", SqliteValueCodec.FormatNullableString(trimmedReason));
            revokeInvites.Parameters.AddWithValue("$now", nowIso);
            revokeInvites.Parameters.AddWithValue("$user_id", canonicalUserId);
            await revokeInvites.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await ArchiveRoutesAndRevokeManagedBotsSqlAsync(connection, transaction, canonicalUserId, nowIso, ct).ConfigureAwait(false);
    }

    private static async Task ArchiveRoutesAndRevokeManagedBotsSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalUserId,
        string nowIso,
        CancellationToken ct)
    {
        using (SqliteCommand archiveRoutes = connection.CreateCommand())
        {
            archiveRoutes.Transaction = transaction;
            archiveRoutes.CommandText = """
                UPDATE topic_patient_routes
                SET route_status = 'archived',
                    updated_at_utc = $now
                WHERE user_id = $user_id AND route_status = 'active';
                """;
            archiveRoutes.Parameters.AddWithValue("$now", nowIso);
            archiveRoutes.Parameters.AddWithValue("$user_id", canonicalUserId);
            await archiveRoutes.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using SqliteCommand revokeManagedBots = connection.CreateCommand();
        revokeManagedBots.Transaction = transaction;
        revokeManagedBots.CommandText = """
            UPDATE managed_specialist_bots
            SET status = 'revoked',
                updated_at_utc = $now
            WHERE user_id = $user_id AND status = 'active';
            """;
        revokeManagedBots.Parameters.AddWithValue("$now", nowIso);
        revokeManagedBots.Parameters.AddWithValue("$user_id", canonicalUserId);
        await revokeManagedBots.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ApplyNonRevokedStatusUpdateSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AccountRecord existing,
        string canonicalUserId,
        AccountStatus newStatus,
        DateTimeOffset updatedAtUtc,
        string nowIso,
        CancellationToken ct)
    {
        DateTimeOffset? activatedAt = null;
        if (newStatus != AccountStatus.PendingOnboarding)
        {
            activatedAt = existing.ActivatedAtUtc ?? (newStatus == AccountStatus.Active ? updatedAtUtc : null);
        }

        using SqliteCommand statusCmd = connection.CreateCommand();
        statusCmd.Transaction = transaction;
        statusCmd.CommandText = """
            UPDATE accounts
            SET status = $status,
                activated_at_utc = $activated_at,
                updated_at_utc = $now,
                revoked_at_utc = NULL,
                revocation_reason = NULL
            WHERE user_id = $user_id;
            """;
        statusCmd.Parameters.AddWithValue("$status", SqliteValueCodec.ToWireEnum(newStatus));
        statusCmd.Parameters.AddWithValue("$activated_at", SqliteValueCodec.FormatNullableUtc(activatedAt));
        statusCmd.Parameters.AddWithValue("$now", nowIso);
        statusCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        await statusCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OnboardingInviteRecord> RegenerateInviteAsync(
        Guid userId,
        Guid inviteId,
        ReadOnlyMemory<byte> tokenSha256,
        int ttlMinutes,
        DateTimeOffset issuedAtUtc,
        CancellationToken ct)
    {
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalInviteId = VaultKeyManager.ValidateAndFormatUuidV7(inviteId, nameof(inviteId));
        OnboardingInviteRecord.ValidateTokenSha256(tokenSha256);
        OnboardingInviteRecord.ValidateTtlMinutes(ttlMinutes);
        DateTimeOffset expiresAtUtc = issuedAtUtc.AddMinutes(ttlMinutes);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await SupersedePendingAndInsertNewInviteAsync(
                    connection,
                    sqliteTx,
                    userId,
                    canonicalUserId,
                    canonicalInviteId,
                    tokenSha256,
                    issuedAtUtc,
                    expiresAtUtc,
                    ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }

            return new OnboardingInviteRecord(
                InviteId: inviteId,
                UserId: userId,
                TokenSha256: tokenSha256.ToArray(),
                State: OnboardingInviteState.Pending,
                RevocationReason: null,
                CreatedAtUtc: issuedAtUtc,
                ExpiresAtUtc: expiresAtUtc,
                RedeemedAtUtc: null,
                RedeemedByTelegramUserId: null,
                RedeemedTelegramChatId: null,
                RevokedAtUtc: null);
        }
    }

    private static async Task SupersedePendingAndInsertNewInviteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid userId,
        string canonicalUserId,
        string canonicalInviteId,
        ReadOnlyMemory<byte> tokenSha256,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc,
        CancellationToken ct)
    {
        AccountRecord account = await ReadAccountByIdInternalAsync(connection, transaction, userId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Account '{canonicalUserId}' does not exist.");

        if (account.Status == AccountStatus.Revoked)
        {
            throw new InvalidOperationException("Cannot regenerate onboarding invites for a revoked account.");
        }

        using (SqliteCommand supersedeCmd = connection.CreateCommand())
        {
            supersedeCmd.Transaction = transaction;
            supersedeCmd.CommandText = """
                UPDATE onboarding_invites
                SET invite_state = 'revoked',
                    revocation_reason = 'superseded_by_regeneration',
                    revoked_at_utc = $now
                WHERE user_id = $user_id AND invite_state = 'pending';
                """;
            supersedeCmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(issuedAtUtc));
            supersedeCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            await supersedeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await InsertInviteRowAsync(connection, transaction, canonicalInviteId, canonicalUserId, tokenSha256, issuedAtUtc, expiresAtUtc, ct).ConfigureAwait(false);
        await IncrementRevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        await InsertAuditEventInternalAsync(
            connection,
            transaction,
            new NewSecurityAuditEvent(
                OccurredAtUtc: issuedAtUtc,
                EventType: SecurityAuditEventType.InviteIssued,
                Outcome: SecurityAuditOutcome.Allowed,
                ActorKind: SecurityAuditActorKind.CliAdmin,
                UserId: userId),
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<InviteRedemptionResult> RedeemInviteAtomicallyAsync(
        ReadOnlyMemory<byte> tokenSha256,
        Guid bindingId,
        long telegramUserId,
        long telegramChatId,
        DateTimeOffset redeemedAtUtc,
        CancellationToken ct)
    {
        OnboardingInviteRecord.ValidateTokenSha256(tokenSha256);
        string canonicalBindingId = VaultKeyManager.ValidateAndFormatUuidV7(bindingId, nameof(bindingId));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(telegramUserId, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(telegramChatId, 0);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                List<OnboardingInviteRecord> allInvites = await LoadAllInvitesInternalAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                OnboardingInviteRecord? matchedInvite = FindInviteConstantTime(allInvites, tokenSha256.Span);

                InviteRedemptionResult? rejection = await ValidateMatchedInviteForRedemptionAsync(
                    connection,
                    sqliteTx,
                    matchedInvite,
                    telegramUserId,
                    telegramChatId,
                    redeemedAtUtc,
                    ct).ConfigureAwait(false);
                if (rejection is not null)
                {
                    return rejection;
                }

                return await ExecuteVerifiedInviteRedemptionAsync(
                    connection,
                    sqliteTx,
                    matchedInvite!,
                    canonicalBindingId,
                    telegramUserId,
                    telegramChatId,
                    redeemedAtUtc,
                    ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<InviteRedemptionResult?> ValidateMatchedInviteForRedemptionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OnboardingInviteRecord? matchedInvite,
        long telegramUserId,
        long telegramChatId,
        DateTimeOffset redeemedAtUtc,
        CancellationToken ct)
    {
        if (matchedInvite is null)
        {
            await InsertAuditEventInternalAsync(
                connection,
                transaction,
                new NewSecurityAuditEvent(
                    OccurredAtUtc: redeemedAtUtc,
                    EventType: SecurityAuditEventType.InviteRejected,
                    Outcome: SecurityAuditOutcome.Denied,
                    ActorKind: SecurityAuditActorKind.TelegramUser,
                    TelegramUserId: telegramUserId,
                    TelegramChatId: telegramChatId,
                    DetailsJson: "{\"reason\":\"not_found_or_invalid\"}"),
                ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new InviteRedemptionResult(InviteRedemptionStatus.NotFoundOrInvalid, null, null, null);
        }

        if (matchedInvite.State == OnboardingInviteState.Redeemed)
        {
            await RecordInviteRejectionAndCommitAsync(connection, transaction, redeemedAtUtc, matchedInvite.UserId, telegramUserId, telegramChatId, "already_redeemed", ct).ConfigureAwait(false);
            return new InviteRedemptionResult(InviteRedemptionStatus.AlreadyRedeemed, null, null, matchedInvite);
        }

        if (matchedInvite.State is OnboardingInviteState.Revoked or OnboardingInviteState.RevokedLeakedInGroup)
        {
            await RecordInviteRejectionAndCommitAsync(connection, transaction, redeemedAtUtc, matchedInvite.UserId, telegramUserId, telegramChatId, "revoked", ct).ConfigureAwait(false);
            return new InviteRedemptionResult(InviteRedemptionStatus.Revoked, null, null, matchedInvite);
        }

        if (matchedInvite.State == OnboardingInviteState.Expired || redeemedAtUtc >= matchedInvite.ExpiresAtUtc)
        {
            return await HandleExpiredInviteAttemptAsync(connection, transaction, matchedInvite, telegramUserId, telegramChatId, redeemedAtUtc, ct).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<InviteRedemptionResult> HandleExpiredInviteAttemptAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OnboardingInviteRecord matchedInvite,
        long telegramUserId,
        long telegramChatId,
        DateTimeOffset redeemedAtUtc,
        CancellationToken ct)
    {
        OnboardingInviteRecord expiredInvite = matchedInvite;
        if (matchedInvite.State == OnboardingInviteState.Pending)
        {
            using SqliteCommand expireCmd = connection.CreateCommand();
            expireCmd.Transaction = transaction;
            expireCmd.CommandText = """
                UPDATE onboarding_invites
                SET invite_state = 'expired'
                WHERE invite_id = $invite_id AND invite_state = 'pending';
                """;
            expireCmd.Parameters.AddWithValue("$invite_id", UuidV7.FormatCanonical(matchedInvite.InviteId));
            await expireCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            expiredInvite = matchedInvite with { State = OnboardingInviteState.Expired };
        }

        await RecordInviteRejectionAndCommitAsync(connection, transaction, redeemedAtUtc, matchedInvite.UserId, telegramUserId, telegramChatId, "expired", ct).ConfigureAwait(false);
        return new InviteRedemptionResult(InviteRedemptionStatus.Expired, null, null, expiredInvite);
    }

    private static async Task<InviteRedemptionResult> ExecuteVerifiedInviteRedemptionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OnboardingInviteRecord matchedInvite,
        string canonicalBindingId,
        long telegramUserId,
        long telegramChatId,
        DateTimeOffset redeemedAtUtc,
        CancellationToken ct)
    {
        AccountRecord? account = await ReadAccountByIdInternalAsync(connection, transaction, matchedInvite.UserId, ct).ConfigureAwait(false);
        if (account is null || account.Status is AccountStatus.Suspended or AccountStatus.Revoked)
        {
            await RecordInviteRejectionAndCommitAsync(connection, transaction, redeemedAtUtc, matchedInvite.UserId, telegramUserId, telegramChatId, "account_unavailable", ct).ConfigureAwait(false);
            return new InviteRedemptionResult(InviteRedemptionStatus.AccountUnavailable, null, null, matchedInvite);
        }

        if (await HasConflictingTelegramBindingAsync(connection, transaction, matchedInvite.UserId, telegramUserId, telegramChatId, ct).ConfigureAwait(false))
        {
            await RecordInviteRejectionAndCommitAsync(connection, transaction, redeemedAtUtc, matchedInvite.UserId, telegramUserId, telegramChatId, "telegram_already_bound", ct).ConfigureAwait(false);
            return new InviteRedemptionResult(InviteRedemptionStatus.TelegramAlreadyBound, null, null, matchedInvite);
        }

        bool markedRedeemed = await TryMarkInviteRedeemedAndUpsertBindingAsync(
            connection,
            transaction,
            matchedInvite,
            canonicalBindingId,
            telegramUserId,
            telegramChatId,
            SqliteValueCodec.FormatUtc(redeemedAtUtc),
            ct).ConfigureAwait(false);
        if (!markedRedeemed)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new InviteRedemptionResult(InviteRedemptionStatus.AlreadyRedeemed, null, null, matchedInvite);
        }

        await IncrementRevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        await InsertAuditEventInternalAsync(
            connection,
            transaction,
            new NewSecurityAuditEvent(
                OccurredAtUtc: redeemedAtUtc,
                EventType: SecurityAuditEventType.InviteRedeemed,
                Outcome: SecurityAuditOutcome.Allowed,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: matchedInvite.UserId,
                TelegramUserId: telegramUserId,
                TelegramChatId: telegramChatId),
            ct).ConfigureAwait(false);

        TelegramBindingRecord binding = await ReadBindingByUserAndChatInternalAsync(connection, transaction, telegramUserId, telegramChatId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Persisted Telegram binding could not be reloaded.");
        OnboardingInviteRecord redeemedInvite = matchedInvite with
        {
            State = OnboardingInviteState.Redeemed,
            RedeemedAtUtc = redeemedAtUtc,
            RedeemedByTelegramUserId = telegramUserId,
            RedeemedTelegramChatId = telegramChatId,
        };

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new InviteRedemptionResult(InviteRedemptionStatus.Redeemed, account, binding, redeemedInvite);
    }

    private static async Task<bool> TryMarkInviteRedeemedAndUpsertBindingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OnboardingInviteRecord matchedInvite,
        string canonicalBindingId,
        long telegramUserId,
        long telegramChatId,
        string redeemedIso,
        CancellationToken ct)
    {
        string canonicalInviteId = UuidV7.FormatCanonical(matchedInvite.InviteId);
        string canonicalUserId = UuidV7.FormatCanonical(matchedInvite.UserId);

        using (SqliteCommand redeemCmd = connection.CreateCommand())
        {
            redeemCmd.Transaction = transaction;
            redeemCmd.CommandText = """
                UPDATE onboarding_invites
                SET invite_state = 'redeemed',
                    redeemed_at_utc = $now,
                    redeemed_by_telegram_user_id = $tg_user,
                    redeemed_telegram_chat_id = $tg_chat
                WHERE invite_id = $invite_id AND invite_state = 'pending';
                """;
            redeemCmd.Parameters.AddWithValue("$now", redeemedIso);
            redeemCmd.Parameters.AddWithValue("$tg_user", telegramUserId);
            redeemCmd.Parameters.AddWithValue("$tg_chat", telegramChatId);
            redeemCmd.Parameters.AddWithValue("$invite_id", canonicalInviteId);
            if (await redeemCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
            {
                return false;
            }
        }

        using SqliteCommand bindCmd = connection.CreateCommand();
        bindCmd.Transaction = transaction;
        bindCmd.CommandText = """
            INSERT INTO telegram_bindings (
                binding_id, user_id, telegram_user_id, telegram_chat_id,
                chat_type, redeemed_invite_id, is_active, bound_at_utc, revoked_at_utc
            ) VALUES (
                $binding_id, $user_id, $tg_user, $tg_chat,
                'private', $invite_id, 1, $now, NULL
            )
            ON CONFLICT(telegram_user_id) DO UPDATE SET
                telegram_chat_id = excluded.telegram_chat_id,
                redeemed_invite_id = excluded.redeemed_invite_id,
                is_active = 1,
                bound_at_utc = excluded.bound_at_utc,
                revoked_at_utc = NULL
            WHERE telegram_bindings.user_id = excluded.user_id;
            """;
        bindCmd.Parameters.AddWithValue("$binding_id", canonicalBindingId);
        bindCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        bindCmd.Parameters.AddWithValue("$tg_user", telegramUserId);
        bindCmd.Parameters.AddWithValue("$tg_chat", telegramChatId);
        bindCmd.Parameters.AddWithValue("$invite_id", canonicalInviteId);
        bindCmd.Parameters.AddWithValue("$now", redeemedIso);
        await bindCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> RevokeGroupLeakedTokenAsync(
        ReadOnlyMemory<byte> tokenSha256,
        long? leakedByTelegramUserId,
        long leakedInTelegramChatId,
        DateTimeOffset revokedAtUtc,
        CancellationToken ct)
    {
        OnboardingInviteRecord.ValidateTokenSha256(tokenSha256);
        string revokedIso = SqliteValueCodec.FormatUtc(revokedAtUtc);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                List<OnboardingInviteRecord> allInvites = await LoadAllInvitesInternalAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                OnboardingInviteRecord? matched = FindInviteConstantTime(allInvites, tokenSha256.Span);
                if (matched is null || matched.State != OnboardingInviteState.Pending)
                {
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    return false;
                }

                if (!await TryBurnLeakedInviteSqlAsync(connection, sqliteTx, matched.InviteId, revokedIso, ct).ConfigureAwait(false))
                {
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    return false;
                }

                await IncrementRevisionAsync(connection, sqliteTx, ct).ConfigureAwait(false);
                await InsertAuditEventInternalAsync(
                    connection,
                    sqliteTx,
                    new NewSecurityAuditEvent(
                        OccurredAtUtc: revokedAtUtc,
                        EventType: SecurityAuditEventType.InviteRevokedLeakedInGroup,
                        Outcome: SecurityAuditOutcome.Denied,
                        ActorKind: SecurityAuditActorKind.SystemGuard,
                        UserId: matched.UserId,
                        TelegramUserId: leakedByTelegramUserId,
                        TelegramChatId: leakedInTelegramChatId,
                        DetailsJson: "{\"reason\":\"revoked_leaked_in_group\"}"),
                    ct).ConfigureAwait(false);

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return true;
            }
        }
    }

    private static async Task<bool> TryBurnLeakedInviteSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid inviteId,
        string revokedIso,
        CancellationToken ct)
    {
        using SqliteCommand burnCmd = connection.CreateCommand();
        burnCmd.Transaction = transaction;
        burnCmd.CommandText = """
            UPDATE onboarding_invites
            SET invite_state = 'revoked_leaked_in_group',
                revocation_reason = 'revoked_leaked_in_group',
                revoked_at_utc = $now
            WHERE invite_id = $invite_id AND invite_state = 'pending';
            """;
        burnCmd.Parameters.AddWithValue("$now", revokedIso);
        burnCmd.Parameters.AddWithValue("$invite_id", UuidV7.FormatCanonical(inviteId));
        return await burnCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<(TelegramBindingRecord Binding, AccountRecord Account)?> GetActiveBindingAsync(
        long telegramUserId,
        long telegramChatId,
        CancellationToken ct)
    {
        if (telegramUserId <= 0 || telegramChatId <= 0)
        {
            return null;
        }

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            TelegramBindingRecord? binding = await ReadBindingByUserAndChatInternalAsync(
                connection,
                transaction: null,
                telegramUserId,
                telegramChatId,
                ct).ConfigureAwait(false);
            if (binding is null || !binding.IsActive)
            {
                return null;
            }

            AccountRecord? account = await ReadAccountByIdInternalAsync(connection, transaction: null, binding.UserId, ct).ConfigureAwait(false);
            if (account is null || account.Status is AccountStatus.Suspended or AccountStatus.Revoked)
            {
                return null;
            }

            return (binding, account);
        }
    }

    /// <inheritdoc />
    public async Task<TopicPatientRouteRecord?> ResolveActiveTopicRouteAsync(
        long telegramChatId,
        int messageThreadId,
        CancellationToken ct)
    {
        if (telegramChatId <= 0 || messageThreadId < 0)
        {
            return null;
        }

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = SelectActiveRouteByThreadSql;
            cmd.Parameters.AddWithValue("$chat_id", telegramChatId);
            cmd.Parameters.AddWithValue("$thread_id", messageThreadId);

            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapRoute(reader) : null;
            }
        }
    }

    /// <inheritdoc />
    public async Task<TopicPatientRouteRecord?> GetTopicRouteByPatientAndPurposeAsync(
        Guid userId,
        Guid patientId,
        TopicPurpose topicPurpose,
        CancellationToken ct)
    {
        if (userId == Guid.Empty || patientId == Guid.Empty)
        {
            return null;
        }

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await ReadRouteByPatientAndPurposeInternalAsync(
                connection,
                transaction: null,
                userId,
                patientId,
                topicPurpose,
                ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TopicPatientRouteRecord>> ListTopicRoutesByUserAsync(
        Guid userId,
        CancellationToken ct)
    {
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = SelectRoutesByUserSql;
            cmd.Parameters.AddWithValue("$user_id", canonicalUserId);

            List<TopicPatientRouteRecord> routes = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    routes.Add(MapRoute(reader));
                }
            }

            return routes;
        }
    }

    /// <inheritdoc />
    public async Task<TopicPatientRouteRecord> UpsertTopicRouteAsync(
        UpsertTopicRouteRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string canonicalRouteId = VaultKeyManager.ValidateAndFormatUuidV7(request.RouteId, nameof(request));
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(request.UserId, nameof(request));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(request.PatientId, nameof(request));
        if (request.TelegramChatId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "TelegramChatId must be strictly positive.");
        }

        TopicPatientRouteRecord.ValidateThreadAssignment(request.MessageThreadId, request.TopicPurpose, request.Relationship);
        string timestampIso = SqliteValueCodec.FormatUtc(request.TimestampUtc);
        string wirePurpose = SqliteValueCodec.ToWireEnum(request.TopicPurpose);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                await ExecuteTopicRouteUpsertSqlAsync(
                    connection,
                    sqliteTx,
                    canonicalRouteId,
                    canonicalUserId,
                    request.TelegramChatId,
                    request.MessageThreadId,
                    canonicalPatientId,
                    wirePurpose,
                    timestampIso,
                    ct).ConfigureAwait(false);

                await InsertAuditEventInternalAsync(
                    connection,
                    sqliteTx,
                    new NewSecurityAuditEvent(
                        OccurredAtUtc: request.TimestampUtc,
                        EventType: SecurityAuditEventType.TopicRouteBound,
                        Outcome: SecurityAuditOutcome.Allowed,
                        ActorKind: SecurityAuditActorKind.TelegramUser,
                        UserId: request.UserId,
                        TelegramChatId: request.TelegramChatId,
                        MessageThreadId: request.MessageThreadId,
                        PatientId: request.PatientId,
                        DetailsJson: $"{{\"topic_purpose\":\"{wirePurpose}\"}}"),
                    ct).ConfigureAwait(false);

                TopicPatientRouteRecord persisted = await ReadRouteByPatientAndPurposeInternalAsync(
                    connection,
                    sqliteTx,
                    request.UserId,
                    request.PatientId,
                    request.TopicPurpose,
                    ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Upserted topic route could not be reloaded.");

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return persisted;
            }
        }
    }

    private static async Task ExecuteTopicRouteUpsertSqlAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string canonicalRouteId,
        string canonicalUserId,
        long telegramChatId,
        int messageThreadId,
        string canonicalPatientId,
        string wirePurpose,
        string timestampIso,
        CancellationToken ct)
    {
        using SqliteCommand upsertCmd = connection.CreateCommand();
        upsertCmd.Transaction = transaction;
        upsertCmd.CommandText = """
            INSERT INTO topic_patient_routes (
                route_id, user_id, telegram_chat_id, message_thread_id,
                patient_id, topic_purpose, route_status, created_at_utc, updated_at_utc
            ) VALUES (
                $route_id, $user_id, $chat_id, $thread_id,
                $patient_id, $purpose, 'active', $now, $now
            )
            ON CONFLICT(user_id, patient_id, topic_purpose) DO UPDATE SET
                telegram_chat_id = excluded.telegram_chat_id,
                message_thread_id = excluded.message_thread_id,
                route_status = 'active',
                updated_at_utc = excluded.updated_at_utc;
            """;
        upsertCmd.Parameters.AddWithValue("$route_id", canonicalRouteId);
        upsertCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        upsertCmd.Parameters.AddWithValue("$chat_id", telegramChatId);
        upsertCmd.Parameters.AddWithValue("$thread_id", messageThreadId);
        upsertCmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
        upsertCmd.Parameters.AddWithValue("$purpose", wirePurpose);
        upsertCmd.Parameters.AddWithValue("$now", timestampIso);
        await upsertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ArchiveTopicRouteAsync(
        Guid routeId,
        DateTimeOffset archivedAtUtc,
        CancellationToken ct)
    {
        string canonicalRouteId = VaultKeyManager.ValidateAndFormatUuidV7(routeId, nameof(routeId));
        string archivedIso = SqliteValueCodec.FormatUtc(archivedAtUtc);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                SqliteTransaction sqliteTx = (SqliteTransaction)transaction;
                using (SqliteCommand cmd = connection.CreateCommand())
                {
                    cmd.Transaction = sqliteTx;
                    cmd.CommandText = """
                        UPDATE topic_patient_routes
                        SET route_status = 'archived',
                            updated_at_utc = $now
                        WHERE route_id = $route_id;
                        """;
                    cmd.Parameters.AddWithValue("$now", archivedIso);
                    cmd.Parameters.AddWithValue("$route_id", canonicalRouteId);
                    await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await InsertAuditEventInternalAsync(
                    connection,
                    sqliteTx,
                    new NewSecurityAuditEvent(
                        OccurredAtUtc: archivedAtUtc,
                        EventType: SecurityAuditEventType.TopicRouteArchived,
                        Outcome: SecurityAuditOutcome.Allowed,
                        ActorKind: SecurityAuditActorKind.TelegramUser),
                    ct).ConfigureAwait(false);

                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryRecordProcessedUpdateAsync(
        long updateId,
        long telegramChatId,
        DateTimeOffset receivedAtUtc,
        CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO processed_updates (update_id, telegram_chat_id, received_at_utc)
                VALUES ($update_id, $chat_id, $received_at);
                """;
            cmd.Parameters.AddWithValue("$update_id", updateId);
            cmd.Parameters.AddWithValue("$chat_id", telegramChatId);
            cmd.Parameters.AddWithValue("$received_at", SqliteValueCodec.FormatUtc(receivedAtUtc));
            int inserted = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return inserted == 1;
        }
    }

    /// <inheritdoc />
    public async Task<int> PruneProcessedUpdatesBeforeAsync(DateTimeOffset cutoffUtc, CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM processed_updates WHERE received_at_utc < $cutoff;";
            cmd.Parameters.AddWithValue("$cutoff", SqliteValueCodec.FormatUtc(cutoffUtc));
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<long> AppendSecurityAuditEventAsync(NewSecurityAuditEvent auditEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        SqliteValueCodec.EnsureJsonObject(auditEvent.DetailsJson, nameof(auditEvent));

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await InsertAuditEventInternalAsync(connection, transaction: null, auditEvent, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<ManagedSpecialistBotRecord> UpsertManagedSpecialistBotAsync(
        UpsertManagedSpecialistBotRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string canonicalRecordId = VaultKeyManager.ValidateAndFormatUuidV7(request.BotRecordId, nameof(request));
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(request.UserId, nameof(request));
        if (request.OwnerTelegramUserId <= 0 || request.ManagedBotUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "OwnerTelegramUserId and ManagedBotUserId must be strictly positive.");
        }

        if (string.IsNullOrWhiteSpace(request.BotUsername) || string.IsNullOrWhiteSpace(request.BotDisplayName))
        {
            throw new ArgumentException("BotUsername and BotDisplayName must not be blank.", nameof(request));
        }

        string normalizedUsername = request.BotUsername.Trim().TrimStart('@');
        string normalizedName = request.BotDisplayName.Trim();
        string wirePersona = SqliteValueCodec.ToWireEnum(request.PersonaKind);
        string nowIso = SqliteValueCodec.FormatUtc(request.TimestampUtc);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using (SqliteCommand upsertCmd = connection.CreateCommand())
            {
                upsertCmd.CommandText = """
                    INSERT INTO managed_specialist_bots (
                        bot_record_id, user_id, owner_telegram_id, managed_bot_user_id,
                        bot_username, bot_display_name, persona_kind, status, created_at_utc, updated_at_utc
                    ) VALUES (
                        $record_id, $user_id, $owner_tg_id, $bot_tg_id,
                        $username, $display_name, $persona, 'active', $now, $now
                    )
                    ON CONFLICT(user_id, persona_kind) DO UPDATE SET
                        owner_telegram_id = excluded.owner_telegram_id,
                        managed_bot_user_id = excluded.managed_bot_user_id,
                        bot_username = excluded.bot_username,
                        bot_display_name = excluded.bot_display_name,
                        status = 'active',
                        updated_at_utc = excluded.updated_at_utc;
                    """;
                upsertCmd.Parameters.AddWithValue("$record_id", canonicalRecordId);
                upsertCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
                upsertCmd.Parameters.AddWithValue("$owner_tg_id", request.OwnerTelegramUserId);
                upsertCmd.Parameters.AddWithValue("$bot_tg_id", request.ManagedBotUserId);
                upsertCmd.Parameters.AddWithValue("$username", normalizedUsername);
                upsertCmd.Parameters.AddWithValue("$display_name", normalizedName);
                upsertCmd.Parameters.AddWithValue("$persona", wirePersona);
                upsertCmd.Parameters.AddWithValue("$now", nowIso);
                await upsertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return await ReadManagedBotByBotUserIdInternalAsync(connection, request.ManagedBotUserId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Upserted managed specialist bot could not be reloaded.");
        }
    }

    private const string SelectManagedBotsByUserActiveSql = """
        SELECT bot_record_id, user_id, owner_telegram_id, managed_bot_user_id,
               bot_username, bot_display_name, persona_kind, status, created_at_utc, updated_at_utc
        FROM managed_specialist_bots
        WHERE user_id = $user_id AND status = 'active'
        ORDER BY created_at_utc ASC;
        """;

    private const string SelectManagedBotsByUserAllSql = """
        SELECT bot_record_id, user_id, owner_telegram_id, managed_bot_user_id,
               bot_username, bot_display_name, persona_kind, status, created_at_utc, updated_at_utc
        FROM managed_specialist_bots
        WHERE user_id = $user_id
        ORDER BY created_at_utc ASC;
        """;

    private const string SelectManagedBotsActiveSql = """
        SELECT bot_record_id, user_id, owner_telegram_id, managed_bot_user_id,
               bot_username, bot_display_name, persona_kind, status, created_at_utc, updated_at_utc
        FROM managed_specialist_bots
        WHERE status = 'active'
        ORDER BY created_at_utc ASC;
        """;

    private const string SelectManagedBotsAllSql = """
        SELECT bot_record_id, user_id, owner_telegram_id, managed_bot_user_id,
               bot_username, bot_display_name, persona_kind, status, created_at_utc, updated_at_utc
        FROM managed_specialist_bots
        ORDER BY created_at_utc ASC;
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ManagedSpecialistBotRecord>> ListManagedSpecialistBotsAsync(
        Guid? userId,
        bool activeOnly,
        CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            if (userId.HasValue && activeOnly)
            {
                cmd.CommandText = SelectManagedBotsByUserActiveSql;
                cmd.Parameters.AddWithValue("$user_id", VaultKeyManager.ValidateAndFormatUuidV7(userId.Value, nameof(userId)));
            }
            else if (userId.HasValue)
            {
                cmd.CommandText = SelectManagedBotsByUserAllSql;
                cmd.Parameters.AddWithValue("$user_id", VaultKeyManager.ValidateAndFormatUuidV7(userId.Value, nameof(userId)));
            }
            else if (activeOnly)
            {
                cmd.CommandText = SelectManagedBotsActiveSql;
            }
            else
            {
                cmd.CommandText = SelectManagedBotsAllSql;
            }

            List<ManagedSpecialistBotRecord> results = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    results.Add(MapManagedSpecialistBot(reader));
                }
            }

            return results;
        }
    }

    /// <inheritdoc />
    public async Task<ManagedSpecialistBotRecord?> GetManagedSpecialistBotByBotUserIdAsync(
        long managedBotUserId,
        CancellationToken ct)
    {
        if (managedBotUserId <= 0)
        {
            return null;
        }

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await ReadManagedBotByBotUserIdInternalAsync(connection, managedBotUserId, ct).ConfigureAwait(false);
        }
    }

    private static async Task<ManagedSpecialistBotRecord?> ReadManagedBotByBotUserIdInternalAsync(
        SqliteConnection connection,
        long managedBotUserId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT bot_record_id, user_id, owner_telegram_id, managed_bot_user_id,
                   bot_username, bot_display_name, persona_kind, status, created_at_utc, updated_at_utc
            FROM managed_specialist_bots
            WHERE managed_bot_user_id = $bot_tg_id;
            """;
        cmd.Parameters.AddWithValue("$bot_tg_id", managedBotUserId);

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapManagedSpecialistBot(reader) : null;
        }
    }

    private static ManagedSpecialistBotRecord MapManagedSpecialistBot(SqliteDataReader reader) =>
        new(
            BotRecordId: Guid.ParseExact(reader.GetString(0), "D"),
            UserId: Guid.ParseExact(reader.GetString(1), "D"),
            OwnerTelegramUserId: reader.GetInt64(2),
            ManagedBotUserId: reader.GetInt64(3),
            BotUsername: reader.GetString(4),
            BotDisplayName: reader.GetString(5),
            PersonaKind: SqliteValueCodec.ParseWireEnum<SpecialistPersonaKind>(reader.GetString(6)),
            IsActive: string.Equals(reader.GetString(7), "active", StringComparison.Ordinal),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(8)),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(9)));

    /// <summary>
    /// Reads the most recent immutable security audit events from <c>control.db.security_audit_events</c>.
    /// </summary>
    /// <param name="maxResults">Maximum number of events to return (<c>&gt; 0</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Reverse-chronological list of <see cref="SecurityAuditEventRecord"/> entries.</returns>
    public async Task<IReadOnlyList<SecurityAuditEventRecord>> ListSecurityAuditEventsAsync(
        int maxResults,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxResults, 0);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT event_id, occurred_at_utc, event_type, outcome, actor_kind,
                       user_id, telegram_user_id, telegram_chat_id, message_thread_id, patient_id, details_json
                FROM security_audit_events
                ORDER BY event_id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", maxResults);

            List<SecurityAuditEventRecord> events = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    events.Add(MapAuditEvent(reader));
                }
            }

            return events;
        }
    }

    private static SecurityAuditEventRecord MapAuditEvent(SqliteDataReader reader) =>
        new(
            EventId: reader.GetInt64(0),
            OccurredAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(1)),
            EventType: SqliteValueCodec.ParseWireEnum<SecurityAuditEventType>(reader.GetString(2)),
            Outcome: SqliteValueCodec.ParseWireEnum<SecurityAuditOutcome>(reader.GetString(3)),
            ActorKind: SqliteValueCodec.ParseWireEnum<SecurityAuditActorKind>(reader.GetString(4)),
            UserId: SqliteValueCodec.ReadNullableGuid(reader, 5),
            TelegramUserId: SqliteValueCodec.ReadNullableInt64(reader, 6),
            TelegramChatId: SqliteValueCodec.ReadNullableInt64(reader, 7),
            MessageThreadId: SqliteValueCodec.ReadNullableInt32(reader, 8),
            PatientId: SqliteValueCodec.ReadNullableGuid(reader, 9),
            DetailsJson: reader.GetString(10));

    /// <inheritdoc />
    public async Task<InboundUpdateInboxRecord> RecordInboundInboxAsync(
        EnqueueInboundInboxRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        SqliteValueCodec.EnsureJsonObject(request.EnvelopeJson, nameof(request));

        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(request.UserId, nameof(request));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(request.PatientId, nameof(request));
        string? canonicalRouteId = request.RouteId.HasValue
            ? VaultKeyManager.ValidateAndFormatUuidV7(request.RouteId.Value, nameof(request))
            : null;
        string wirePurpose = SqliteValueCodec.ToWireEnum(request.TopicPurpose);
        string nowIso = SqliteValueCodec.FormatUtc(request.ReceivedAtUtc);

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO inbound_update_inbox (
                    inbox_id, user_id, patient_id, route_id, topic_purpose,
                    allowlist_revision, envelope_json, relay_status, created_at_utc, updated_at_utc
                )
                VALUES (
                    $inbox_id, $user_id, $patient_id, $route_id, $purpose,
                    $rev, $envelope, 'accepted_pending_dispatch', $now, $now
                );
                """;
            cmd.Parameters.AddWithValue("$inbox_id", request.UpdateId);
            cmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            cmd.Parameters.AddWithValue("$patient_id", canonicalPatientId);
            cmd.Parameters.AddWithValue("$route_id", SqliteValueCodec.FormatNullableString(canonicalRouteId));
            cmd.Parameters.AddWithValue("$purpose", wirePurpose);
            cmd.Parameters.AddWithValue("$rev", Math.Max(1L, request.AllowlistRevision));
            cmd.Parameters.AddWithValue("$envelope", request.EnvelopeJson);
            cmd.Parameters.AddWithValue("$now", nowIso);
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            return await ReadInboundInboxByIdAsync(connection, request.UpdateId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Recorded inbound_update_inbox entry could not be reloaded.");
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<InboundUpdateInboxRecord>> ListPendingInboundInboxAsync(
        int maxResults,
        CancellationToken ct)
    {
        int clamped = Math.Clamp(maxResults <= 0 ? 50 : maxResults, 1, 500);
        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT inbox_id, user_id, patient_id, route_id, topic_purpose,
                       allowlist_revision, envelope_json, relay_status, created_at_utc, updated_at_utc
                FROM inbound_update_inbox
                WHERE relay_status = 'accepted_pending_dispatch'
                ORDER BY created_at_utc ASC, inbox_id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", clamped);

            List<InboundUpdateInboxRecord> rows = [];
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    rows.Add(MapInboundInboxRecord(reader));
                }
            }

            return rows;
        }
    }

    /// <inheritdoc />
    public async Task UpdateInboundInboxStatusAsync(
        long inboxId,
        InboundInboxRelayStatus newStatus,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        string wireStatus = newStatus switch
        {
            InboundInboxRelayStatus.AcceptedPendingDispatch => "accepted_pending_dispatch",
            InboundInboxRelayStatus.Dispatched => "dispatched",
            InboundInboxRelayStatus.AbortedRevoked => "aborted_revoked",
            _ => throw new ArgumentOutOfRangeException(nameof(newStatus), newStatus, "Unsupported inbox relay status."),
        };

        SqliteConnection connection = await _connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE inbound_update_inbox
                SET relay_status = $status, updated_at_utc = $now
                WHERE inbox_id = $inbox_id;
                """;
            cmd.Parameters.AddWithValue("$status", wireStatus);
            cmd.Parameters.AddWithValue("$now", SqliteValueCodec.FormatUtc(updatedAtUtc));
            cmd.Parameters.AddWithValue("$inbox_id", inboxId);
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<InboundUpdateInboxRecord?> ReadInboundInboxByIdAsync(
        SqliteConnection connection,
        long inboxId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT inbox_id, user_id, patient_id, route_id, topic_purpose,
                   allowlist_revision, envelope_json, relay_status, created_at_utc, updated_at_utc
            FROM inbound_update_inbox
            WHERE inbox_id = $inbox_id;
            """;
        cmd.Parameters.AddWithValue("$inbox_id", inboxId);

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapInboundInboxRecord(reader) : null;
        }
    }

    private static InboundUpdateInboxRecord MapInboundInboxRecord(SqliteDataReader reader) =>
        new(
            InboxId: reader.GetInt64(0),
            UserId: Guid.ParseExact(reader.GetString(1), "D"),
            PatientId: Guid.ParseExact(reader.GetString(2), "D"),
            RouteId: SqliteValueCodec.ReadNullableGuid(reader, 3),
            TopicPurpose: SqliteValueCodec.ParseWireEnum<TopicPurpose>(reader.GetString(4)),
            AllowlistRevision: reader.GetInt64(5),
            EnvelopeJson: reader.GetString(6),
            RelayStatus: reader.GetString(7) switch
            {
                "dispatched" => InboundInboxRelayStatus.Dispatched,
                "aborted_revoked" => InboundInboxRelayStatus.AbortedRevoked,
                _ => InboundInboxRelayStatus.AcceptedPendingDispatch,
            },
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(8)),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(9)));

    private static OnboardingInviteRecord? FindInviteConstantTime(
        List<OnboardingInviteRecord> invites,
        ReadOnlySpan<byte> candidateDigest)
    {
        OnboardingInviteRecord? match = null;
        for (int i = 0; i < invites.Count; i++)
        {
            OnboardingInviteRecord current = invites[i];
            bool equal = CryptographicOperations.FixedTimeEquals(current.TokenSha256.Span, candidateDigest);
            if (equal && match is null)
            {
                match = current;
            }
        }

        return match;
    }

    private static async Task RecordInviteRejectionAndCommitAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DateTimeOffset occurredAtUtc,
        Guid userId,
        long telegramUserId,
        long telegramChatId,
        string reasonCode,
        CancellationToken ct)
    {
        await InsertAuditEventInternalAsync(
            connection,
            transaction,
            new NewSecurityAuditEvent(
                OccurredAtUtc: occurredAtUtc,
                EventType: SecurityAuditEventType.InviteRejected,
                Outcome: SecurityAuditOutcome.Denied,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: userId,
                TelegramUserId: telegramUserId,
                TelegramChatId: telegramChatId,
                DetailsJson: $"{{\"reason\":\"{reasonCode}\"}}"),
            ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> HasConflictingTelegramBindingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid targetUserId,
        long telegramUserId,
        long telegramChatId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT user_id
            FROM telegram_bindings
            WHERE telegram_user_id = $tg_user OR telegram_chat_id = $tg_chat;
            """;
        cmd.Parameters.AddWithValue("$tg_user", telegramUserId);
        cmd.Parameters.AddWithValue("$tg_chat", telegramChatId);

        string expectedUser = UuidV7.FormatCanonical(targetUserId);
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string boundUser = reader.GetString(0);
                if (!string.Equals(boundUser, expectedUser, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static async Task IncrementRevisionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = IncrementRevisionSql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<long> InsertAuditEventInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        NewSecurityAuditEvent auditEvent,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO security_audit_events (
                occurred_at_utc, event_type, outcome, actor_kind,
                user_id, telegram_user_id, telegram_chat_id, message_thread_id, patient_id, details_json
            ) VALUES (
                $occurred_at, $event_type, $outcome, $actor_kind,
                $user_id, $tg_user, $tg_chat, $thread_id, $patient_id, $details_json
            );
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$occurred_at", SqliteValueCodec.FormatUtc(auditEvent.OccurredAtUtc));
        cmd.Parameters.AddWithValue("$event_type", SqliteValueCodec.ToWireEnum(auditEvent.EventType));
        cmd.Parameters.AddWithValue("$outcome", SqliteValueCodec.ToWireEnum(auditEvent.Outcome));
        cmd.Parameters.AddWithValue("$actor_kind", SqliteValueCodec.ToWireEnum(auditEvent.ActorKind));
        cmd.Parameters.AddWithValue("$user_id", SqliteValueCodec.FormatNullableGuid(auditEvent.UserId));
        cmd.Parameters.AddWithValue("$tg_user", SqliteValueCodec.FormatNullableObject(auditEvent.TelegramUserId));
        cmd.Parameters.AddWithValue("$tg_chat", SqliteValueCodec.FormatNullableObject(auditEvent.TelegramChatId));
        cmd.Parameters.AddWithValue("$thread_id", SqliteValueCodec.FormatNullableObject(auditEvent.MessageThreadId));
        cmd.Parameters.AddWithValue("$patient_id", SqliteValueCodec.FormatNullableGuid(auditEvent.PatientId));
        cmd.Parameters.AddWithValue("$details_json", auditEvent.DetailsJson);

        object? scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is long eventId ? eventId : 0L;
    }

    private static async Task<AccountRecord?> ReadAccountByIdInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid userId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = SelectAccountByIdSql;
        cmd.Parameters.AddWithValue("$user_id", UuidV7.FormatCanonical(userId));

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapAccount(reader) : null;
        }
    }

    private static async Task<List<OnboardingInviteRecord>> LoadAllInvitesInternalAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = SelectAllInvitesSql;

        List<OnboardingInviteRecord> invites = [];
        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                invites.Add(MapInvite(reader));
            }
        }

        return invites;
    }

    private static async Task<TelegramBindingRecord?> ReadBindingByUserAndChatInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        long telegramUserId,
        long telegramChatId,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT binding_id, user_id, telegram_user_id, telegram_chat_id,
                   redeemed_invite_id, is_active, bound_at_utc, revoked_at_utc
            FROM telegram_bindings
            WHERE telegram_user_id = $tg_user AND telegram_chat_id = $tg_chat;
            """;
        cmd.Parameters.AddWithValue("$tg_user", telegramUserId);
        cmd.Parameters.AddWithValue("$tg_chat", telegramChatId);

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            return new TelegramBindingRecord(
                BindingId: SqliteValueCodec.ReadGuid(reader, 0),
                UserId: SqliteValueCodec.ReadGuid(reader, 1),
                TelegramUserId: reader.GetInt64(2),
                TelegramChatId: reader.GetInt64(3),
                RedeemedInviteId: SqliteValueCodec.ReadGuid(reader, 4),
                IsActive: reader.GetInt64(5) == 1L,
                BoundAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(6)),
                RevokedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 7));
        }
    }

    private static async Task<TopicPatientRouteRecord?> ReadRouteByPatientAndPurposeInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid userId,
        Guid patientId,
        TopicPurpose purpose,
        CancellationToken ct)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = SelectRouteByPatientPurposeSql;
        cmd.Parameters.AddWithValue("$user_id", UuidV7.FormatCanonical(userId));
        cmd.Parameters.AddWithValue("$patient_id", UuidV7.FormatCanonical(patientId));
        cmd.Parameters.AddWithValue("$purpose", SqliteValueCodec.ToWireEnum(purpose));

        SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapRoute(reader) : null;
        }
    }

    private static AccountRecord MapAccount(SqliteDataReader reader) =>
        new(
            UserId: SqliteValueCodec.ReadGuid(reader, 0),
            DisplayName: reader.GetString(1),
            VaultKdfSalt: (byte[])reader.GetValue(2),
            Status: SqliteValueCodec.ParseWireEnum<AccountStatus>(reader.GetString(3)),
            PreferredLanguageTag: reader.GetString(4),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(5)),
            ActivatedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 6),
            UpdatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(7)),
            RevokedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 8),
            RevocationReason: SqliteValueCodec.ReadNullableString(reader, 9));

    private static OnboardingInviteRecord MapInvite(SqliteDataReader reader) =>
        new(
            InviteId: SqliteValueCodec.ReadGuid(reader, 0),
            UserId: SqliteValueCodec.ReadGuid(reader, 1),
            TokenSha256: (byte[])reader.GetValue(2),
            State: SqliteValueCodec.ParseWireEnum<OnboardingInviteState>(reader.GetString(3)),
            RevocationReason: SqliteValueCodec.ReadNullableString(reader, 4),
            CreatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(5)),
            ExpiresAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(6)),
            RedeemedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 7),
            RedeemedByTelegramUserId: SqliteValueCodec.ReadNullableInt64(reader, 8),
            RedeemedTelegramChatId: SqliteValueCodec.ReadNullableInt64(reader, 9),
            RevokedAtUtc: SqliteValueCodec.ReadNullableUtc(reader, 10));

    private static TopicPatientRouteRecord MapRoute(SqliteDataReader reader) =>
        new(
            routeId: SqliteValueCodec.ReadGuid(reader, 0),
            userId: SqliteValueCodec.ReadGuid(reader, 1),
            telegramChatId: reader.GetInt64(2),
            messageThreadId: reader.GetInt32(3),
            patientId: SqliteValueCodec.ReadGuid(reader, 4),
            topicPurpose: SqliteValueCodec.ParseWireEnum<TopicPurpose>(reader.GetString(5)),
            routeStatus: SqliteValueCodec.ParseWireEnum<TopicRouteStatus>(reader.GetString(6)),
            createdAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(7)),
            updatedAtUtc: SqliteValueCodec.ParseUtc(reader.GetString(8)));
}
