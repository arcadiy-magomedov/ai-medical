using System.Globalization;
using System.Text.Json;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;
using static AiMedical.Cli.CliWireContracts;

namespace AiMedical.Cli;

internal static class CliProvisioningCommands
{
    private const int MaxDisplayNameLength = 64;
    private const int MaxReasonLength = 500;
    private const string SqliteIsoUtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private const string DisplayIsoUtcFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static async Task<int> ExecuteUserCreateAsync(
        string? rawDisplayName,
        int? cliTtlMinutes,
        CliInvocationContext context,
        CancellationToken ct)
    {
        string displayName = ValidateDisplayName(rawDisplayName);
        int ttlMinutes = CliConfigurationResolver.ResolveAndValidateTtlMinutes(cliTtlMinutes, context.Environment);
        CliConfigurationResolver.EnsureTelemetryDisabledForCommand(context.Environment);
        string botUsername = CliConfigurationResolver.ResolveAndValidateBotUsername(
            context.CliBotUsername,
            context.CliBotUsernameExplicit,
            context.Environment);
        string dataRoot = CliConfigurationResolver.ResolveAndValidateDataRoot(
            context.CliDataRoot,
            context.CliDataRootExplicit,
            context.Environment);

        using VaultKeyManager keyManager = CliConfigurationResolver.CreateVaultKeyManager(dataRoot, context.Environment);
        EnsureAuxiliaryDirectories(keyManager.DataRoot);

        SqlCipherConnectionFactory connectionFactory = new(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(connectionFactory, context.TimeProvider, ct).ConfigureAwait(false);

        DateTimeOffset nowUtc = context.TimeProvider.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(nowUtc);
        Guid inviteId = UuidV7.NewUuidV7(nowUtc);
        ReadOnlyMemory<byte> accountSalt = VaultKeyManager.GenerateAccountSalt();
        keyManager.StageAccountSalt(userId, accountSalt.Span);

        string vaultPath = keyManager.ProvisionUserVaultDirectories(userId);
        try
        {
            await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(
                userId,
                accountSalt,
                connectionFactory,
                context.TimeProvider,
                ct).ConfigureAwait(false);

            GeneratedInviteToken generatedToken = InviteTokenGenerator.Generate();
            SqliteControlPlaneRepository repository = new(connectionFactory);
            (AccountRecord account, OnboardingInviteRecord invite) = await repository.CreateAccountWithInviteAsync(
                new CreateAccountRequest(
                    UserId: userId,
                    InviteId: inviteId,
                    DisplayName: displayName,
                    VaultKdfSalt: accountSalt,
                    TokenSha256: generatedToken.TokenSha256,
                    TtlMinutes: ttlMinutes,
                    PreferredLanguageTag: "en",
                    CreatedAtUtc: nowUtc),
                ct).ConfigureAwait(false);

            string onboardingUrl = InviteTokenGenerator.BuildTelegramDeepLink(botUsername, generatedToken.PlaintextToken);
            WriteUserCreateOutput(context, account, invite, vaultPath, ttlMinutes, onboardingUrl);
            return (int)CliExitCode.Success;
        }
        catch
        {
            keyManager.ClearStagedAccountSalt(userId);
            TryCleanupDirectory(vaultPath);
            throw;
        }
    }

    public static async Task<int> ExecuteUserListAsync(
        string? rawStatusFilter,
        CliInvocationContext context,
        CancellationToken ct)
    {
        AccountStatus? statusFilter = ValidateOptionalStatusFilter(rawStatusFilter);
        CliConfigurationResolver.EnsureTelemetryDisabledForCommand(context.Environment);
        string dataRoot = CliConfigurationResolver.ResolveAndValidateDataRoot(
            context.CliDataRoot,
            context.CliDataRootExplicit,
            context.Environment);

        using VaultKeyManager keyManager = CliConfigurationResolver.CreateVaultKeyManager(dataRoot, context.Environment);
        SqlCipherConnectionFactory connectionFactory = new(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(connectionFactory, context.TimeProvider, ct).ConfigureAwait(false);

        SqliteControlPlaneRepository repository = new(connectionFactory);
        IReadOnlyList<AccountRecord> accounts = await repository.ListAccountsAsync(statusFilter, ct).ConfigureAwait(false);
        (Dictionary<Guid, (long TelegramUserId, long TelegramChatId)> bindings, Dictionary<Guid, LatestInviteSummary> invites) =
            await LoadAccountListEnrichmentAsync(connectionFactory, ct).ConfigureAwait(false);

        DateTimeOffset nowUtc = context.TimeProvider.GetUtcNow();
        List<UserListItemDto> rows = BuildUserListRows(accounts, bindings, invites, nowUtc);
        WriteUserListOutput(context, rows, invites, nowUtc);
        return (int)CliExitCode.Success;
    }

    public static async Task<int> ExecuteInviteRegenerateAsync(
        string? rawUserId,
        int? cliTtlMinutes,
        bool rebind,
        CliInvocationContext context,
        CancellationToken ct)
    {
        Guid userId = ParseRequiredUserId(rawUserId);
        int ttlMinutes = CliConfigurationResolver.ResolveAndValidateTtlMinutes(cliTtlMinutes, context.Environment);
        CliConfigurationResolver.EnsureTelemetryDisabledForCommand(context.Environment);
        string botUsername = CliConfigurationResolver.ResolveAndValidateBotUsername(
            context.CliBotUsername,
            context.CliBotUsernameExplicit,
            context.Environment);
        string dataRoot = CliConfigurationResolver.ResolveAndValidateDataRoot(
            context.CliDataRoot,
            context.CliDataRootExplicit,
            context.Environment);

        using VaultKeyManager keyManager = CliConfigurationResolver.CreateVaultKeyManager(dataRoot, context.Environment);
        SqlCipherConnectionFactory connectionFactory = new(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(connectionFactory, context.TimeProvider, ct).ConfigureAwait(false);

        DateTimeOffset nowUtc = context.TimeProvider.GetUtcNow();
        DateTimeOffset expiresAtUtc = nowUtc.AddMinutes(ttlMinutes);
        Guid inviteId = UuidV7.NewUuidV7(nowUtc);
        GeneratedInviteToken generatedToken = InviteTokenGenerator.Generate();

        int invalidatedCount = await ExecuteRegenerateTransactionAsync(
            connectionFactory,
            userId,
            inviteId,
            generatedToken.TokenSha256,
            rebind,
            nowUtc,
            expiresAtUtc,
            ct).ConfigureAwait(false);

        string onboardingUrl = InviteTokenGenerator.BuildTelegramDeepLink(botUsername, generatedToken.PlaintextToken);
        WriteInviteRegenerateOutput(context, userId, inviteId, rebind, invalidatedCount, ttlMinutes, expiresAtUtc, onboardingUrl);
        return (int)CliExitCode.Success;
    }

    public static async Task<int> ExecuteUserRevokeAsync(
        string? rawUserId,
        string? rawReason,
        bool purgeVault,
        CliInvocationContext context,
        CancellationToken ct)
    {
        Guid userId = ParseRequiredUserId(rawUserId);
        string? reason = ValidateOptionalReason(rawReason);
        CliConfigurationResolver.EnsureTelemetryDisabledForCommand(context.Environment);
        string dataRoot = CliConfigurationResolver.ResolveAndValidateDataRoot(
            context.CliDataRoot,
            context.CliDataRootExplicit,
            context.Environment);

        using VaultKeyManager keyManager = CliConfigurationResolver.CreateVaultKeyManager(dataRoot, context.Environment);
        SqlCipherConnectionFactory connectionFactory = new(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(connectionFactory, context.TimeProvider, ct).ConfigureAwait(false);

        SqliteControlPlaneRepository repository = new(connectionFactory);
        AccountRecord? existing = await repository.GetAccountByIdAsync(userId, ct).ConfigureAwait(false);
        if (existing is null)
        {
            throw new CliCommandException(
                CliExitCode.UserNotFound,
                $"User '{UuidV7.FormatCanonical(userId)}' does not exist in control.db.");
        }

        DateTimeOffset nowUtc = context.TimeProvider.GetUtcNow();
        AccountRecord revoked = await repository.UpdateAccountStatusAsync(
            userId,
            AccountStatus.Revoked,
            reason,
            nowUtc,
            ct).ConfigureAwait(false);

        if (purgeVault)
        {
            await repository.PurgeRevokedAccountVaultAsync(userId, ct).ConfigureAwait(false);
        }
        else
        {
            SqliteUiSessionRepository uiSessions = new(connectionFactory, repository, context.TimeProvider);
            _ = await uiSessions.RevokeAllUserSessionsAsync(userId, nowUtc, ct).ConfigureAwait(false);
        }

        WriteUserRevokeOutput(context, revoked, purgeVault, nowUtc);
        return (int)CliExitCode.Success;
    }

    internal static void EnsureAuxiliaryDirectories(string canonicalDataRoot)
    {
        VaultKeyManager.EnsureSecureDirectoryExists(Path.Combine(canonicalDataRoot, "keys"));
        string runtimeDir = Path.Combine(canonicalDataRoot, "runtime");
        VaultKeyManager.EnsureSecureDirectoryExists(runtimeDir);
        VaultKeyManager.EnsureSecureDirectoryExists(Path.Combine(runtimeDir, "copilot-state"));

        string emptyJailDir = Path.Combine(runtimeDir, "empty-jail");
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            if (!Directory.Exists(emptyJailDir))
            {
                Directory.CreateDirectory(emptyJailDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            else
            {
                File.SetUnixFileMode(emptyJailDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }

            return;
        }

        VaultKeyManager.EnsureSecureDirectoryExists(emptyJailDir);
    }

    internal static string FormatDisplayUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString(DisplayIsoUtcFormat, CultureInfo.InvariantCulture);

    private static string FormatSqliteUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString(SqliteIsoUtcFormat, CultureInfo.InvariantCulture);

    private static string ValidateDisplayName(string? rawDisplayName)
    {
        string trimmed = rawDisplayName?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > MaxDisplayNameLength || trimmed.Any(char.IsControl))
        {
            throw new CliCommandException(
                CliExitCode.InvalidUsage,
                $"Option '--display-name' must be a non-empty string between 1 and {MaxDisplayNameLength} characters.");
        }

        return trimmed;
    }

    private static Guid ParseRequiredUserId(string? rawUserId)
    {
        if (!UuidV7.TryParseCanonicalUuid(rawUserId, out Guid userId))
        {
            throw new CliCommandException(
                CliExitCode.InvalidUsage,
                "Option '--user-id' must be a canonical 36-character lowercase UUID.");
        }

        return userId;
    }

    private static AccountStatus? ValidateOptionalStatusFilter(string? rawStatusFilter)
    {
        if (rawStatusFilter is null)
        {
            return null;
        }

        string trimmed = rawStatusFilter.Trim();
        return trimmed switch
        {
            "pending_onboarding" => AccountStatus.PendingOnboarding,
            "active" => AccountStatus.Active,
            "suspended" => AccountStatus.Suspended,
            "revoked" => AccountStatus.Revoked,
            _ => throw new CliCommandException(
                CliExitCode.InvalidUsage,
                "Option '--status' must be one of: pending_onboarding, active, suspended, revoked."),
        };
    }

    private static string? ValidateOptionalReason(string? rawReason)
    {
        if (rawReason is null)
        {
            return null;
        }

        string trimmed = rawReason.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxReasonLength || trimmed.Any(char.IsControl))
        {
            throw new CliCommandException(
                CliExitCode.InvalidUsage,
                $"Option '--reason' must be between 1 and {MaxReasonLength} printable characters when specified.");
        }

        return trimmed;
    }

    private static async Task<int> ExecuteRegenerateTransactionAsync(
        SqlCipherConnectionFactory connectionFactory,
        Guid userId,
        Guid inviteId,
        ReadOnlyMemory<byte> tokenSha256,
        bool rebind,
        DateTimeOffset nowUtc,
        DateTimeOffset expiresAtUtc,
        CancellationToken ct)
    {
        string canonicalUserId = UuidV7.FormatCanonical(userId);
        string canonicalInviteId = UuidV7.FormatCanonical(inviteId);
        string nowIso = FormatSqliteUtc(nowUtc);
        string expiresIso = FormatSqliteUtc(expiresAtUtc);

        SqliteConnection connection = await connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using (SqliteCommand beginCmd = connection.CreateCommand())
            {
                beginCmd.CommandText = "BEGIN IMMEDIATE TRANSACTION;";
                await beginCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            try
            {
                await ValidateAccountEligibilityForInviteAsync(connection, canonicalUserId, rebind, ct).ConfigureAwait(false);
                int invalidatedCount = await SupersedePendingInvitesSqlAsync(connection, canonicalUserId, nowIso, ct).ConfigureAwait(false);

                if (rebind)
                {
                    await DeactivateBindingsAndResetAccountSqlAsync(connection, canonicalUserId, nowIso, ct).ConfigureAwait(false);
                }

                await InsertRegeneratedInviteAndAuditSqlAsync(
                    connection,
                    canonicalInviteId,
                    canonicalUserId,
                    tokenSha256,
                    rebind,
                    invalidatedCount,
                    nowIso,
                    expiresIso,
                    ct).ConfigureAwait(false);

                using (SqliteCommand commitCmd = connection.CreateCommand())
                {
                    commitCmd.CommandText = "COMMIT;";
                    await commitCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                return invalidatedCount;
            }
            catch
            {
                await TryRollbackQuietlyAsync(connection).ConfigureAwait(false);
                throw;
            }
        }
    }

    private static async Task ValidateAccountEligibilityForInviteAsync(
        SqliteConnection connection,
        string canonicalUserId,
        bool rebind,
        CancellationToken ct)
    {
        string? rawStatus;
        using (SqliteCommand accountCmd = connection.CreateCommand())
        {
            accountCmd.CommandText = "SELECT status FROM accounts WHERE user_id = $user_id;";
            accountCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            rawStatus = await accountCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }

        if (rawStatus is null)
        {
            throw new CliCommandException(
                CliExitCode.UserNotFound,
                $"User '{canonicalUserId}' does not exist in control.db.");
        }

        if (string.Equals(rawStatus, "revoked", StringComparison.Ordinal))
        {
            throw new CliCommandException(
                CliExitCode.StateConflict,
                $"Cannot regenerate an onboarding invite for revoked user '{canonicalUserId}'.");
        }

        bool hasActiveBinding;
        using (SqliteCommand bindingCmd = connection.CreateCommand())
        {
            bindingCmd.CommandText = "SELECT count(*) FROM telegram_bindings WHERE user_id = $user_id AND is_active = 1;";
            bindingCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            long count = (long)(await bindingCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            hasActiveBinding = count > 0;
        }

        bool isActiveOrSuspended = string.Equals(rawStatus, "active", StringComparison.Ordinal)
            || string.Equals(rawStatus, "suspended", StringComparison.Ordinal);

        if ((isActiveOrSuspended || hasActiveBinding) && !rebind)
        {
            throw new CliCommandException(
                CliExitCode.StateConflict,
                $"User '{canonicalUserId}' has status '{rawStatus}' or an active Telegram binding; pass '--rebind' to reset and rebind.");
        }
    }

    private static async Task<int> SupersedePendingInvitesSqlAsync(
        SqliteConnection connection,
        string canonicalUserId,
        string nowIso,
        CancellationToken ct)
    {
        using SqliteCommand supersedeCmd = connection.CreateCommand();
        supersedeCmd.CommandText = """
            UPDATE onboarding_invites
            SET invite_state = 'revoked',
                revocation_reason = 'superseded_by_regeneration',
                revoked_at_utc = $now
            WHERE user_id = $user_id AND invite_state = 'pending';
            """;
        supersedeCmd.Parameters.AddWithValue("$now", nowIso);
        supersedeCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        return await supersedeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task DeactivateBindingsAndResetAccountSqlAsync(
        SqliteConnection connection,
        string canonicalUserId,
        string nowIso,
        CancellationToken ct)
    {
        using (SqliteCommand unbindCmd = connection.CreateCommand())
        {
            unbindCmd.CommandText = """
                UPDATE telegram_bindings
                SET is_active = 0,
                    revoked_at_utc = coalesce(revoked_at_utc, $now)
                WHERE user_id = $user_id AND is_active = 1;
                """;
            unbindCmd.Parameters.AddWithValue("$now", nowIso);
            unbindCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            await unbindCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using (SqliteCommand archiveRoutesCmd = connection.CreateCommand())
        {
            archiveRoutesCmd.CommandText = """
                UPDATE topic_patient_routes
                SET route_status = 'archived',
                    updated_at_utc = $now
                WHERE user_id = $user_id AND route_status = 'active';
                """;
            archiveRoutesCmd.Parameters.AddWithValue("$now", nowIso);
            archiveRoutesCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            await archiveRoutesCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using SqliteCommand resetAccountCmd = connection.CreateCommand();
        resetAccountCmd.CommandText = """
            UPDATE accounts
            SET status = 'pending_onboarding',
                activated_at_utc = NULL,
                updated_at_utc = $now,
                revoked_at_utc = NULL,
                revocation_reason = NULL
            WHERE user_id = $user_id;
            """;
        resetAccountCmd.Parameters.AddWithValue("$now", nowIso);
        resetAccountCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        await resetAccountCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertRegeneratedInviteAndAuditSqlAsync(
        SqliteConnection connection,
        string canonicalInviteId,
        string canonicalUserId,
        ReadOnlyMemory<byte> tokenSha256,
        bool rebind,
        int invalidatedCount,
        string nowIso,
        string expiresIso,
        CancellationToken ct)
    {
        using (SqliteCommand insertInviteCmd = connection.CreateCommand())
        {
            insertInviteCmd.CommandText = """
                INSERT INTO onboarding_invites (
                    invite_id, user_id, token_sha256, invite_state, revocation_reason,
                    created_at_utc, expires_at_utc, redeemed_at_utc,
                    redeemed_by_telegram_user_id, redeemed_telegram_chat_id, revoked_at_utc
                ) VALUES (
                    $invite_id, $user_id, $token_sha256, 'pending', NULL,
                    $created_at, $expires_at, NULL, NULL, NULL, NULL
                );
                """;
            insertInviteCmd.Parameters.AddWithValue("$invite_id", canonicalInviteId);
            insertInviteCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
            insertInviteCmd.Parameters.AddWithValue("$token_sha256", tokenSha256.ToArray());
            insertInviteCmd.Parameters.AddWithValue("$created_at", nowIso);
            insertInviteCmd.Parameters.AddWithValue("$expires_at", expiresIso);
            await insertInviteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using (SqliteCommand revCmd = connection.CreateCommand())
        {
            revCmd.CommandText = "UPDATE control_state SET allowlist_revision = allowlist_revision + 1 WHERE singleton_id = 1;";
            await revCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string detailsJson = $"{{\"rebind\":{(rebind ? "true" : "false")},\"invalidated_invites\":{invalidatedCount.ToString(CultureInfo.InvariantCulture)}}}";
        using SqliteCommand auditCmd = connection.CreateCommand();
        auditCmd.CommandText = """
            INSERT INTO security_audit_events (
                occurred_at_utc, event_type, outcome, actor_kind,
                user_id, telegram_user_id, telegram_chat_id, message_thread_id, patient_id, details_json
            ) VALUES (
                $occurred_at, 'invite_issued', 'allowed', 'cli_admin',
                $user_id, NULL, NULL, NULL, NULL, $details_json
            );
            """;
        auditCmd.Parameters.AddWithValue("$occurred_at", nowIso);
        auditCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        auditCmd.Parameters.AddWithValue("$details_json", detailsJson);
        await auditCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task TryRollbackQuietlyAsync(SqliteConnection connection)
    {
        try
        {
            using SqliteCommand rollbackCmd = connection.CreateCommand();
            rollbackCmd.CommandText = "ROLLBACK;";
            await rollbackCmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (SqliteException)
        {
            // Ignore secondary rollback errors when transaction already aborted.
        }
    }

    private static async Task<(Dictionary<Guid, (long TelegramUserId, long TelegramChatId)> Bindings, Dictionary<Guid, LatestInviteSummary> Invites)>
        LoadAccountListEnrichmentAsync(SqlCipherConnectionFactory connectionFactory, CancellationToken ct)
    {
        Dictionary<Guid, (long TelegramUserId, long TelegramChatId)> bindings = [];
        Dictionary<Guid, LatestInviteSummary> invites = [];

        SqliteConnection connection = await connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using (SqliteCommand bindingCmd = connection.CreateCommand())
            {
                bindingCmd.CommandText = """
                    SELECT user_id, telegram_user_id, telegram_chat_id
                    FROM telegram_bindings
                    WHERE is_active = 1;
                    """;
                SqliteDataReader reader = await bindingCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        Guid uid = Guid.ParseExact(reader.GetString(0), "D");
                        bindings[uid] = (reader.GetInt64(1), reader.GetInt64(2));
                    }
                }
            }

            using (SqliteCommand inviteCmd = connection.CreateCommand())
            {
                inviteCmd.CommandText = """
                    SELECT user_id, invite_state, expires_at_utc
                    FROM onboarding_invites
                    ORDER BY created_at_utc DESC, rowid DESC;
                    """;
                SqliteDataReader reader = await inviteCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        Guid uid = Guid.ParseExact(reader.GetString(0), "D");
                        if (!invites.ContainsKey(uid))
                        {
                            DateTimeOffset expiresAt = DateTimeOffset.Parse(
                                reader.GetString(2),
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                            invites[uid] = new LatestInviteSummary(reader.GetString(1), expiresAt);
                        }
                    }
                }
            }
        }

        return (bindings, invites);
    }

    private static List<UserListItemDto> BuildUserListRows(
        IReadOnlyList<AccountRecord> accounts,
        Dictionary<Guid, (long TelegramUserId, long TelegramChatId)> bindings,
        Dictionary<Guid, LatestInviteSummary> invites,
        DateTimeOffset nowUtc)
    {
        List<UserListItemDto> rows = new(accounts.Count);
        foreach (AccountRecord account in accounts)
        {
            (long? tgUserId, long? tgChatId) = bindings.TryGetValue(account.UserId, out (long TelegramUserId, long TelegramChatId) bound)
                ? ((long?)bound.TelegramUserId, (long?)bound.TelegramChatId)
                : (null, null);

            string inviteState = "none";
            string? expiresAtIso = null;
            if (invites.TryGetValue(account.UserId, out LatestInviteSummary? latest))
            {
                expiresAtIso = FormatDisplayUtc(latest.ExpiresAtUtc);
                inviteState = string.Equals(latest.RawState, "pending", StringComparison.Ordinal) && nowUtc >= latest.ExpiresAtUtc
                    ? "expired"
                    : latest.RawState;
            }

            rows.Add(new UserListItemDto(
                UserId: UuidV7.FormatCanonical(account.UserId),
                DisplayName: account.DisplayName,
                Status: CliConfigurationResolver.FormatWireEnum(account.Status),
                TelegramUserId: tgUserId,
                TelegramChatId: tgChatId,
                CreatedAtUtc: FormatDisplayUtc(account.CreatedAtUtc),
                ExpiresAtUtc: expiresAtIso,
                InviteState: inviteState));
        }

        return rows;
    }

    private static void WriteUserCreateOutput(
        CliInvocationContext context,
        AccountRecord account,
        OnboardingInviteRecord invite,
        string vaultPath,
        int ttlMinutes,
        string onboardingUrl)
    {
        string userIdText = UuidV7.FormatCanonical(account.UserId);
        string statusText = CliConfigurationResolver.FormatWireEnum(account.Status);
        string expiresIso = FormatDisplayUtc(invite.ExpiresAtUtc);

        if (context.JsonOutput)
        {
            UserCreateJsonResponseDto payload = new(
                Ok: true,
                UserId: userIdText,
                DisplayName: account.DisplayName,
                Status: statusText,
                VaultPath: vaultPath,
                ExpiresAtUtc: expiresIso,
                OnboardingUrl: onboardingUrl);
            context.Stdout.WriteLine(JsonSerializer.Serialize(payload, CliJsonContext.Default.UserCreateJsonResponseDto));
            return;
        }

        context.Stdout.WriteLine("Provisioned encrypted user vault and single-use onboarding invite.");
        context.Stdout.WriteLine();
        context.Stdout.WriteLine($"  User ID:          {userIdText}");
        context.Stdout.WriteLine($"  Display Name:     {account.DisplayName}");
        context.Stdout.WriteLine($"  Status:           {statusText} (primary 'self' patient created upon Telegram onboarding)");
        context.Stdout.WriteLine($"  Vault Path:       {vaultPath}");
        context.Stdout.WriteLine($"  Invite Expires:   {expiresIso} (in {ttlMinutes.ToString(CultureInfo.InvariantCulture)} minutes)");
        context.Stdout.WriteLine();
        context.Stdout.WriteLine("Single-use Telegram onboarding link (share privately in 1:1 chat; shown once):");
        context.Stdout.WriteLine($"  {onboardingUrl}");
    }

    private static void WriteUserListOutput(
        CliInvocationContext context,
        List<UserListItemDto> rows,
        Dictionary<Guid, LatestInviteSummary> invites,
        DateTimeOffset nowUtc)
    {
        if (context.JsonOutput)
        {
            UserListJsonResponseDto payload = new(Ok: true, Count: rows.Count, Users: rows);
            context.Stdout.WriteLine(JsonSerializer.Serialize(payload, CliJsonContext.Default.UserListJsonResponseDto));
            return;
        }

        context.Stdout.WriteLine(
            $"{"USER ID",-36}  {"STATUS",-19}  {"TELEGRAM USER",-13}  {"CHAT ID",-13}  {"CREATED (UTC)",-20}  INVITE STATE");

        foreach (UserListItemDto row in rows)
        {
            string tgUserText = row.TelegramUserId?.ToString(CultureInfo.InvariantCulture) ?? "-";
            string tgChatText = row.TelegramChatId?.ToString(CultureInfo.InvariantCulture) ?? "-";
            Guid uid = Guid.ParseExact(row.UserId, "D");

            string humanInviteState = row.InviteState;
            if (invites.TryGetValue(uid, out LatestInviteSummary? summary)
                && string.Equals(summary.RawState, "pending", StringComparison.Ordinal)
                && nowUtc < summary.ExpiresAtUtc)
            {
                humanInviteState = $"expires {FormatDisplayUtc(summary.ExpiresAtUtc)}";
            }

            context.Stdout.WriteLine(
                $"{row.UserId,-36}  {row.Status,-19}  {tgUserText,-13}  {tgChatText,-13}  {row.CreatedAtUtc,-20}  {humanInviteState}");
        }
    }

    private static void WriteInviteRegenerateOutput(
        CliInvocationContext context,
        Guid userId,
        Guid inviteId,
        bool rebind,
        int invalidatedCount,
        int ttlMinutes,
        DateTimeOffset expiresAtUtc,
        string onboardingUrl)
    {
        string userIdText = UuidV7.FormatCanonical(userId);
        string inviteIdText = UuidV7.FormatCanonical(inviteId);
        string expiresIso = FormatDisplayUtc(expiresAtUtc);

        if (context.JsonOutput)
        {
            InviteRegenerateJsonResponseDto payload = new(
                Ok: true,
                UserId: userIdText,
                InviteId: inviteIdText,
                Status: "pending_onboarding",
                Rebind: rebind,
                InvalidatedInviteCount: invalidatedCount,
                ExpiresAtUtc: expiresIso,
                OnboardingUrl: onboardingUrl);
            context.Stdout.WriteLine(JsonSerializer.Serialize(payload, CliJsonContext.Default.InviteRegenerateJsonResponseDto));
            return;
        }

        string noun = invalidatedCount == 1 ? "invite" : "invites";
        context.Stdout.WriteLine(
            $"Invalidated {invalidatedCount.ToString(CultureInfo.InvariantCulture)} prior {noun} and generated a new single-use onboarding link.");
        context.Stdout.WriteLine();
        context.Stdout.WriteLine($"  User ID:          {userIdText}");
        context.Stdout.WriteLine("  Status:           pending_onboarding");
        context.Stdout.WriteLine($"  Invite Expires:   {expiresIso} (in {ttlMinutes.ToString(CultureInfo.InvariantCulture)} minutes)");
        context.Stdout.WriteLine();
        context.Stdout.WriteLine("Single-use Telegram onboarding link:");
        context.Stdout.WriteLine($"  {onboardingUrl}");
    }

    private static void WriteUserRevokeOutput(
        CliInvocationContext context,
        AccountRecord revoked,
        bool purgeVault,
        DateTimeOffset fallbackRevokedAtUtc)
    {
        string userIdText = UuidV7.FormatCanonical(revoked.UserId);
        string revokedIso = FormatDisplayUtc(revoked.RevokedAtUtc ?? fallbackRevokedAtUtc);

        if (context.JsonOutput)
        {
            UserRevokeJsonResponseDto payload = new(
                Ok: true,
                UserId: userIdText,
                Status: "revoked",
                RevokedAtUtc: revokedIso,
                Reason: revoked.RevocationReason,
                VaultPurged: purgeVault);
            context.Stdout.WriteLine(JsonSerializer.Serialize(payload, CliJsonContext.Default.UserRevokeJsonResponseDto));
            return;
        }

        string retentionText = purgeVault
            ? "Purged encrypted vault and zeroed KDF salt"
            : "Preserved encrypted on disk (pass --purge-vault to permanently erase)";

        context.Stdout.WriteLine("Revoked user access. Active Telegram allowlist binding and pending invites disabled.");
        context.Stdout.WriteLine();
        context.Stdout.WriteLine($"  User ID:          {userIdText}");
        context.Stdout.WriteLine("  Status:           revoked");
        context.Stdout.WriteLine($"  Revoked At (UTC): {revokedIso}");
        context.Stdout.WriteLine($"  Vault Retention:  {retentionText}");
    }

    private static void TryCleanupDirectory(string directoryPath)
    {
        try
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort rollback cleanup; preserve primary storage failure.
        }
    }

    private sealed record LatestInviteSummary(string RawState, DateTimeOffset ExpiresAtUtc);
}
