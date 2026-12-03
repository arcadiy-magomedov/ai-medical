using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Security;
using Azure;
using Azure.Core;
using Azure.Identity;
using Microsoft.Data.Sqlite;
using static AiMedical.Cli.CliWireContracts;

namespace AiMedical.Cli;

internal static partial class CliDoctorRunner
{
    private const string PassStatus = "PASS";
    private const string WarnStatus = "WARN";
    private const string FailStatus = "FAIL";
    private const string AzureAiScope = "https://ai.azure.com/.default";
    private const string DefaultAzureApiVersion = "2024-10-21";

    public static async Task<int> ExecuteAsync(
        bool offline,
        CliInvocationContext context,
        CancellationToken ct)
    {
        List<DoctorCheckItemDto> checks = [];
        checks.Add(CheckTelemetry(context.Environment));

        bool dataRootValid = CliConfigurationResolver.TryResolveDataRootForDoctor(
            context.CliDataRoot,
            context.CliDataRootExplicit,
            context.Environment,
            out string canonicalDataRoot,
            out string? dataRootError);

        if (!dataRootValid)
        {
            string failureReason = context.Redactor.Redact(dataRootError ?? "DataRoot configuration is invalid.");
            checks.Add(new DoctorCheckItemDto("storage.dataroot", FailStatus, failureReason));
            checks.Add(new DoctorCheckItemDto("storage.controldb", FailStatus, "Skipped because storage.dataroot failed."));
            checks.Add(new DoctorCheckItemDto("storage.uservaults", FailStatus, "Skipped because storage.dataroot failed."));
            checks.Add(new DoctorCheckItemDto("crypto.keyring", FailStatus, "Skipped because storage.dataroot failed."));
            checks.Add(new DoctorCheckItemDto("runtime.emptyjail", FailStatus, "Skipped because storage.dataroot failed."));
        }
        else
        {
            await RunStorageAndCryptoChecksAsync(canonicalDataRoot, context, checks, ct).ConfigureAwait(false);
        }

        checks.Add(await CheckInferenceBackendAsync(offline, context, ct).ConfigureAwait(false));
        checks.Add(await CheckTelegramBotApiAsync(offline, context, ct).ConfigureAwait(false));

        int failedCount = checks.Count(static item => string.Equals(item.Status, FailStatus, StringComparison.Ordinal));
        int warningCount = checks.Count(static item => string.Equals(item.Status, WarnStatus, StringComparison.Ordinal));
        int passedCount = checks.Count(static item => string.Equals(item.Status, PassStatus, StringComparison.Ordinal));
        bool healthy = failedCount == 0;
        int exitCode = healthy ? (int)CliExitCode.Success : (int)CliExitCode.DoctorFailed;

        WriteDoctorOutput(context, checks, healthy, exitCode, passedCount, warningCount, failedCount);
        return exitCode;
    }

    private static DoctorCheckItemDto CheckTelemetry(IReadOnlyDictionary<string, string?> environment) =>
        CliConfigurationResolver.IsExplicitTelemetryDisabled(environment, out string detail)
            ? new DoctorCheckItemDto("env.telemetry", PassStatus, detail)
            : new DoctorCheckItemDto("env.telemetry", FailStatus, detail);

    private static async Task RunStorageAndCryptoChecksAsync(
        string canonicalDataRoot,
        CliInvocationContext context,
        List<DoctorCheckItemDto> checks,
        CancellationToken ct)
    {
        DoctorCheckItemDto dataRootCheck = CheckDataRootAclAndWritability(canonicalDataRoot, context.Redactor);
        checks.Add(dataRootCheck);

        VaultKeyManager? keyManager = null;
        try
        {
            if (string.Equals(dataRootCheck.Status, FailStatus, StringComparison.Ordinal))
            {
                checks.Add(new DoctorCheckItemDto("storage.controldb", FailStatus, "Skipped because storage.dataroot failed."));
                checks.Add(new DoctorCheckItemDto("storage.uservaults", FailStatus, "Skipped because storage.dataroot failed."));
                checks.Add(new DoctorCheckItemDto("crypto.keyring", FailStatus, "Skipped because storage.dataroot failed."));
                checks.Add(new DoctorCheckItemDto("runtime.emptyjail", FailStatus, "Skipped because storage.dataroot failed."));
                return;
            }

            (DoctorCheckItemDto keyringCheck, VaultKeyManager? initializedKeyManager) =
                InitializeAndVerifyKeyring(canonicalDataRoot, context);
            keyManager = initializedKeyManager;

            if (keyManager is null)
            {
                checks.Add(new DoctorCheckItemDto("storage.controldb", FailStatus, "Skipped because crypto.keyring initialization failed."));
                checks.Add(new DoctorCheckItemDto("storage.uservaults", FailStatus, "Skipped because crypto.keyring initialization failed."));
                checks.Add(keyringCheck);
                checks.Add(CheckRuntimeEmptyJail(canonicalDataRoot, context.Redactor));
                return;
            }

            SqlCipherConnectionFactory connectionFactory = new(keyManager);
            (DoctorCheckItemDto controlDbCheck, HashSet<Guid> purgedRevokedUsers) =
                await CheckControlDatabaseAsync(connectionFactory, context.TimeProvider, context.Redactor, ct).ConfigureAwait(false);
            checks.Add(controlDbCheck);

            DoctorCheckItemDto userVaultsCheck = await CheckUserVaultsAsync(
                canonicalDataRoot,
                connectionFactory,
                context.TimeProvider,
                purgedRevokedUsers,
                context.Redactor,
                ct).ConfigureAwait(false);
            checks.Add(userVaultsCheck);
            checks.Add(keyringCheck);
            checks.Add(CheckRuntimeEmptyJail(canonicalDataRoot, context.Redactor));
        }
        finally
        {
            keyManager?.Dispose();
        }
    }

    private static DoctorCheckItemDto CheckDataRootAclAndWritability(
        string canonicalDataRoot,
        CliSecretRedactor redactor)
    {
        try
        {
            if (File.Exists(canonicalDataRoot))
            {
                return new DoctorCheckItemDto(
                    "storage.dataroot",
                    FailStatus,
                    $"DataRoot '{canonicalDataRoot}' points to an existing regular file instead of a directory.");
            }

            if (Directory.Exists(canonicalDataRoot))
            {
                bool isInitializedVault = IsInitializedVaultDirectory(canonicalDataRoot);
                if (!isInitializedVault && !Directory.EnumerateFileSystemEntries(canonicalDataRoot).Any())
                {
                    VaultKeyManager.EnsureSecureDirectoryExists(canonicalDataRoot);
                }
            }
            else
            {
                VaultKeyManager.EnsureSecureDirectoryExists(canonicalDataRoot);
            }

            string? aclViolation = InspectExistingDirectoryAclViolation(canonicalDataRoot);
            if (aclViolation is not null)
            {
                return new DoctorCheckItemDto("storage.dataroot", FailStatus, redactor.Redact(aclViolation));
            }

            VaultKeyManager.EnsureSecureDirectoryExists(Path.Combine(canonicalDataRoot, "keys"));
            ProbeDirectoryWritability(canonicalDataRoot);
            return new DoctorCheckItemDto(
                "storage.dataroot",
                PassStatus,
                $"{canonicalDataRoot} (owner-only ACL and writability verified)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SystemException)
        {
            return new DoctorCheckItemDto(
                "storage.dataroot",
                FailStatus,
                redactor.Redact($"DataRoot ACL/writability check failed: {ex.Message}"));
        }
    }

    private static string? InspectExistingDirectoryAclViolation(string canonicalDataRoot)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            const UnixFileMode forbiddenMask =
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

            UnixFileMode mode = File.GetUnixFileMode(canonicalDataRoot);
            if ((mode & forbiddenMask) != UnixFileMode.None)
            {
                return $"DataRoot '{canonicalDataRoot}' has group/other permissions ({mode}); expected 0700 owner-only.";
            }

            string keysDir = Path.Combine(canonicalDataRoot, "keys");
            if (Directory.Exists(keysDir) && (File.GetUnixFileMode(keysDir) & forbiddenMask) != UnixFileMode.None)
            {
                return $"Keyring directory '{keysDir}' has group/other permissions; expected 0700 owner-only.";
            }

            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            return InspectWindowsDirectoryAclViolation(canonicalDataRoot);
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? InspectWindowsDirectoryAclViolation(string canonicalDataRoot)
    {
        DirectoryInfo directoryInfo = new(canonicalDataRoot);
        DirectorySecurity security = directoryInfo.GetAccessControl();
        AuthorizationRuleCollection rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: false,
            targetType: typeof(SecurityIdentifier));

        SecurityIdentifier worldSid = new(WellKnownSidType.WorldSid, domainSid: null);
        SecurityIdentifier anonymousSid = new(WellKnownSidType.AnonymousSid, domainSid: null);
        SecurityIdentifier guestsSid = new(WellKnownSidType.BuiltinGuestsSid, domainSid: null);
        SecurityIdentifier usersSid = new(WellKnownSidType.BuiltinUsersSid, domainSid: null);

        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if (rule.IdentityReference.Equals(worldSid)
                || rule.IdentityReference.Equals(anonymousSid)
                || rule.IdentityReference.Equals(guestsSid)
                || rule.IdentityReference.Equals(usersSid))
            {
                return $"DataRoot '{canonicalDataRoot}' grants explicit access to broad principal '{rule.IdentityReference}'.";
            }
        }

        bool isInitializedVault = IsInitializedVaultDirectory(canonicalDataRoot);
        if (isInitializedVault && !security.AreAccessRulesProtected)
        {
            return $"Initialized DataRoot '{canonicalDataRoot}' does not have ACL inheritance protection enabled.";
        }

        return null;
    }

    private static bool IsInitializedVaultDirectory(string canonicalDataRoot) =>
        File.Exists(Path.Combine(canonicalDataRoot, VaultKeyManager.MasterKeyFileName))
        || File.Exists(Path.Combine(canonicalDataRoot, "control.db"))
        || Directory.Exists(Path.Combine(canonicalDataRoot, "keys"))
        || Directory.Exists(Path.Combine(canonicalDataRoot, "users"));

    private static void ProbeDirectoryWritability(string canonicalDataRoot)
    {
        Span<byte> suffixBytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(suffixBytes);
        string probeFile = Path.Combine(canonicalDataRoot, $".doctor-write-probe-{Convert.ToHexStringLower(suffixBytes)}.tmp");
        try
        {
            FileStreamOptions options = new()
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
            };
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using FileStream stream = new(probeFile, options);
            ReadOnlySpan<byte> marker = "ok"u8;
            stream.Write(marker);
            stream.Flush(flushToDisk: true);
        }
        finally
        {
            if (File.Exists(probeFile))
            {
                File.Delete(probeFile);
            }
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Transfers ownership of VaultKeyManager to RunStorageAndCryptoChecksAsync on success and disposes on failure.")]
    private static (DoctorCheckItemDto Check, VaultKeyManager? KeyManager) InitializeAndVerifyKeyring(
        string canonicalDataRoot,
        CliInvocationContext context)
    {
        VaultKeyManager? keyManager = null;
        try
        {
            string? masterKeyBase64 = CliConfigurationResolver.GetEnvironmentValue(
                context.Environment,
                VaultKeyManager.MasterKeyEnvironmentVariable);

            keyManager = new VaultKeyManager(
                canonicalDataRoot,
                explicitMasterKey: null,
                environmentMasterKeyBase64: masterKeyBase64);

            Guid probeTenantId = UuidV7.NewUuidV7(context.TimeProvider);
            byte[] derivedKey = keyManager.DeriveBlobEncryptionKey(probeTenantId).ToArray();
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] plaintext = Encoding.UTF8.GetBytes("aimed-doctor-keyring-aead-smoke");
            byte[] associatedData = Encoding.UTF8.GetBytes("aimed:doctor:v1");
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[16];
            byte[] roundtrip = new byte[plaintext.Length];

            try
            {
                using (AesGcm aesGcm = new(derivedKey, tagSizeInBytes: 16))
                {
                    aesGcm.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
                    aesGcm.Decrypt(nonce, ciphertext, tag, roundtrip, associatedData);
                }

                if (!CryptographicOperations.FixedTimeEquals(plaintext, roundtrip))
                {
                    keyManager.Dispose();
                    return (new DoctorCheckItemDto("crypto.keyring", FailStatus, "AES-256-GCM round-trip verification mismatch."), null);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(derivedKey);
                CryptographicOperations.ZeroMemory(plaintext);
                CryptographicOperations.ZeroMemory(roundtrip);
            }

            DoctorCheckItemDto check = new(
                "crypto.keyring",
                PassStatus,
                "AES-256-GCM root keyring smoke test passed");
            return (check, keyManager);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            keyManager?.Dispose();
            return (new DoctorCheckItemDto(
                "crypto.keyring",
                FailStatus,
                context.Redactor.Redact($"Root keyring validation failed: {ex.Message}")), null);
        }
    }

    private static async Task<(DoctorCheckItemDto Check, HashSet<Guid> PurgedRevokedUsers)> CheckControlDatabaseAsync(
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        CliSecretRedactor redactor,
        CancellationToken ct)
    {
        HashSet<Guid> purgedUsers = [];
        try
        {
            string controlDbPath = connectionFactory.KeyManager.GetControlDatabasePath();
            if (!File.Exists(controlDbPath))
            {
                await ControlPlaneSchemaMigrator.MigrateAsync(connectionFactory, timeProvider, ct).ConfigureAwait(false);
            }

            SqliteConnection connection = await connectionFactory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                string? cipherErr = await RunCipherIntegrityCheckAsync(connection, ct).ConfigureAwait(false);
                if (cipherErr is not null)
                {
                    return (new DoctorCheckItemDto("storage.controldb", FailStatus, redactor.Redact(cipherErr)), purgedUsers);
                }

                string? integrityErr = await RunStandardIntegrityChecksAsync(connection, ct).ConfigureAwait(false);
                if (integrityErr is not null)
                {
                    return (new DoctorCheckItemDto("storage.controldb", FailStatus, redactor.Redact(integrityErr)), purgedUsers);
                }

                (bool validSchema, int schemaVersion, long accountCount) =
                    await ReadControlPlaneMetadataAndPurgedUsersAsync(connection, purgedUsers, ct).ConfigureAwait(false);
                if (!validSchema && schemaVersion is > 0 and < ControlPlaneSchemaMigrator.CurrentVersion)
                {
                    await ControlPlaneSchemaMigrator.MigrateAsync(connection, timeProvider, ct).ConfigureAwait(false);
                    purgedUsers.Clear();
                    (validSchema, schemaVersion, accountCount) =
                        await ReadControlPlaneMetadataAndPurgedUsersAsync(connection, purgedUsers, ct).ConfigureAwait(false);
                }

                if (!validSchema)
                {
                    return (new DoctorCheckItemDto(
                        "storage.controldb",
                        FailStatus,
                        $"Unexpected control.db schema version {schemaVersion.ToString(CultureInfo.InvariantCulture)} (expected {ControlPlaneSchemaMigrator.CurrentVersion.ToString(CultureInfo.InvariantCulture)})."),
                        purgedUsers);
                }

                return (new DoctorCheckItemDto(
                    "storage.controldb",
                    PassStatus,
                    $"SQLCipher WAL healthy (schema v{schemaVersion.ToString(CultureInfo.InvariantCulture)}, {accountCount.ToString(CultureInfo.InvariantCulture)} provisioned accounts)"),
                    purgedUsers);
            }
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (new DoctorCheckItemDto(
                "storage.controldb",
                FailStatus,
                redactor.Redact($"control.db SQLCipher check failed: {ex.Message}")),
                purgedUsers);
        }
    }

    private static async Task<DoctorCheckItemDto> CheckUserVaultsAsync(
        string canonicalDataRoot,
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        HashSet<Guid> purgedRevokedUsers,
        CliSecretRedactor redactor,
        CancellationToken ct)
    {
        string usersRoot = Path.Combine(canonicalDataRoot, "users");
        if (!Directory.Exists(usersRoot))
        {
            return new DoctorCheckItemDto("storage.uservaults", PassStatus, "0/0 SQLCipher user vaults verified");
        }

        try
        {
            int verifiedCount = 0;
            foreach (string userDir in Directory.EnumerateDirectories(usersRoot))
            {
                string folderName = Path.GetFileName(userDir);
                if (!UuidV7.TryParseCanonicalUuidV7(folderName, out Guid userId))
                {
                    return new DoctorCheckItemDto(
                        "storage.uservaults",
                        FailStatus,
                        $"Unexpected non-UUIDv7 directory '{folderName}' under users/.");
                }

                string medicalDbPath = Path.Combine(userDir, "medical.db");
                if (!File.Exists(medicalDbPath) && purgedRevokedUsers.Contains(userId))
                {
                    continue;
                }

                string? vaultFailure = await VerifySingleUserVaultAsync(
                    userDir,
                    medicalDbPath,
                    userId,
                    connectionFactory,
                    timeProvider,
                    ct).ConfigureAwait(false);
                if (vaultFailure is not null)
                {
                    return new DoctorCheckItemDto("storage.uservaults", FailStatus, redactor.Redact(vaultFailure));
                }

                verifiedCount++;
            }

            string countText = verifiedCount.ToString(CultureInfo.InvariantCulture);
            return new DoctorCheckItemDto(
                "storage.uservaults",
                PassStatus,
                $"{countText}/{countText} SQLCipher user vaults passed PRAGMA quick_check");
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new DoctorCheckItemDto(
                "storage.uservaults",
                FailStatus,
                redactor.Redact($"User vault verification failed: {ex.Message}"));
        }
    }

    private static async Task<string?> VerifySingleUserVaultAsync(
        string userDir,
        string medicalDbPath,
        Guid userId,
        SqlCipherConnectionFactory connectionFactory,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        string canonicalUserId = UuidV7.FormatCanonical(userId);
        if (!File.Exists(medicalDbPath))
        {
            return $"Missing medical.db for provisioned user '{canonicalUserId}'.";
        }

        string blobsDir = Path.Combine(userDir, "blobs");
        if (!Directory.Exists(blobsDir))
        {
            return $"Missing blobs/ directory for provisioned user '{canonicalUserId}'.";
        }

        (string? initialFailure, long initialVersion) = await InspectReadOnlyUserVaultAsync(userId, canonicalUserId, connectionFactory, ct)
            .ConfigureAwait(false);
        if (initialFailure is not null)
        {
            return initialFailure;
        }

        if (initialVersion is > 0 and < MedicalVaultSchemaMigrator.CurrentVersion)
        {
            SqliteConnection writableConnection = await connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
            await using (writableConnection.ConfigureAwait(false))
            {
                await MedicalVaultSchemaMigrator.MigrateAsync(writableConnection, timeProvider, ct).ConfigureAwait(false);
            }

            (string? migratedFailure, long migratedVersion) = await InspectReadOnlyUserVaultAsync(userId, canonicalUserId, connectionFactory, ct)
                .ConfigureAwait(false);
            if (migratedFailure is not null)
            {
                return migratedFailure;
            }

            initialVersion = migratedVersion;
        }

        if (initialVersion != MedicalVaultSchemaMigrator.CurrentVersion)
        {
            return $"Vault '{canonicalUserId}' has unexpected schema version {initialVersion.ToString(CultureInfo.InvariantCulture)}.";
        }

        return null;
    }

    private static async Task<(string? Failure, long SchemaVersion)> InspectReadOnlyUserVaultAsync(
        Guid userId,
        string canonicalUserId,
        SqlCipherConnectionFactory connectionFactory,
        CancellationToken ct)
    {
        SqliteConnection connection = await connectionFactory.OpenReadOnlyMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            string? cipherErr = await RunCipherIntegrityCheckAsync(connection, ct).ConfigureAwait(false);
            if (cipherErr is not null)
            {
                return ($"Vault '{canonicalUserId}': {cipherErr}", 0L);
            }

            using (SqliteCommand quickCmd = connection.CreateCommand())
            {
                quickCmd.CommandText = "PRAGMA quick_check;";
                string? quickResult = await quickCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
                if (!string.Equals(quickResult, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return ($"Vault '{canonicalUserId}' failed PRAGMA quick_check: {quickResult ?? "null"}.", 0L);
                }
            }

            using SqliteCommand versionCmd = connection.CreateCommand();
            versionCmd.CommandText = "SELECT coalesce(max(version), 0) FROM schema_migrations;";
            long version = (long)(await versionCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            return (null, version);
        }
    }

    private static async Task<string?> RunCipherIntegrityCheckAsync(SqliteConnection connection, CancellationToken ct)
    {
        using SqliteCommand cipherCmd = connection.CreateCommand();
        cipherCmd.CommandText = "PRAGMA cipher_integrity_check;";
        SqliteDataReader reader = await cipherCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string rowText = reader.GetString(0);
                if (!string.Equals(rowText, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return $"PRAGMA cipher_integrity_check failed: {rowText}";
                }
            }
        }

        return null;
    }

    private static async Task<string?> RunStandardIntegrityChecksAsync(SqliteConnection connection, CancellationToken ct)
    {
        using (SqliteCommand integrityCmd = connection.CreateCommand())
        {
            integrityCmd.CommandText = "PRAGMA integrity_check;";
            string? integrityResult = await integrityCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return $"PRAGMA integrity_check failed: {integrityResult ?? "null"}";
            }
        }

        using (SqliteCommand quickCmd = connection.CreateCommand())
        {
            quickCmd.CommandText = "PRAGMA quick_check;";
            string? quickResult = await quickCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
            if (!string.Equals(quickResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return $"PRAGMA quick_check failed: {quickResult ?? "null"}";
            }
        }

        using SqliteCommand journalCmd = connection.CreateCommand();
        journalCmd.CommandText = "PRAGMA journal_mode;";
        string? journalMode = await journalCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            return $"control.db journal_mode is '{journalMode ?? "null"}'; expected 'wal'.";
        }

        return null;
    }

    private static async Task<(bool ValidSchema, int Version, long AccountCount)> ReadControlPlaneMetadataAndPurgedUsersAsync(
        SqliteConnection connection,
        HashSet<Guid> purgedUsers,
        CancellationToken ct)
    {
        int schemaVersion;
        using (SqliteCommand tableExistsCmd = connection.CreateCommand())
        {
            tableExistsCmd.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type = 'table' AND name = 'schema_migrations';";
            long tableExists = (long)(await tableExistsCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            if (tableExists == 0)
            {
                return (false, 0, 0L);
            }
        }

        using (SqliteCommand versionCmd = connection.CreateCommand())
        {
            versionCmd.CommandText = "SELECT coalesce(max(version), 0) FROM schema_migrations;";
            schemaVersion = Convert.ToInt32(await versionCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L, CultureInfo.InvariantCulture);
        }

        if (schemaVersion != ControlPlaneSchemaMigrator.CurrentVersion)
        {
            return (false, schemaVersion, 0L);
        }

        long accountCount;
        using (SqliteCommand countCmd = connection.CreateCommand())
        {
            countCmd.CommandText = "SELECT count(*) FROM accounts;";
            accountCount = (long)(await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
        }

        using (SqliteCommand purgedCmd = connection.CreateCommand())
        {
            purgedCmd.CommandText = "SELECT user_id, vault_kdf_salt FROM accounts WHERE status = 'revoked';";
            SqliteDataReader reader = await purgedCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    byte[] salt = (byte[])reader.GetValue(1);
                    if (IsAllZero(salt))
                    {
                        purgedUsers.Add(Guid.ParseExact(reader.GetString(0), "D"));
                    }
                }
            }
        }

        return (true, schemaVersion, accountCount);
    }

    private static bool IsAllZero(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            if (value != 0)
            {
                return false;
            }
        }

        return bytes.Length > 0;
    }

    private static DoctorCheckItemDto CheckRuntimeEmptyJail(string canonicalDataRoot, CliSecretRedactor redactor)
    {
        try
        {
            CliProvisioningCommands.EnsureAuxiliaryDirectories(canonicalDataRoot);
            string emptyJailDir = Path.Combine(canonicalDataRoot, "runtime", "empty-jail");
            DirectoryInfo jailInfo = new(emptyJailDir);

            if (jailInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return new DoctorCheckItemDto(
                    "runtime.emptyjail",
                    FailStatus,
                    $"'{emptyJailDir}' must not be a symbolic link or reparse point.");
            }

            if (Directory.EnumerateFileSystemEntries(emptyJailDir).Any())
            {
                return new DoctorCheckItemDto(
                    "runtime.emptyjail",
                    FailStatus,
                    $"'{emptyJailDir}' is non-empty; CopilotClientMode.Empty jail must contain zero entries.");
            }

            return new DoctorCheckItemDto(
                "runtime.emptyjail",
                PassStatus,
                $"{emptyJailDir} verified (CopilotClientMode.Empty)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DoctorCheckItemDto(
                "runtime.emptyjail",
                FailStatus,
                redactor.Redact($"runtime/empty-jail check failed: {ex.Message}"));
        }
    }

    private static async Task<DoctorCheckItemDto> CheckInferenceBackendAsync(
        bool offline,
        CliInvocationContext context,
        CancellationToken ct)
    {
        bool boundCleanly = CliConfigurationResolver.TryBindInferenceOptions(
            context.Environment,
            out LlmInferenceOptions options,
            out IReadOnlyList<string> bindingErrors);
        InferenceValidationResult validation = InferenceOptionsValidator.Validate(options);

        if (!boundCleanly || !validation.IsValid)
        {
            string combined = string.Join(" ", bindingErrors.Concat(validation.Errors));
            return new DoctorCheckItemDto("inference.backend", FailStatus, context.Redactor.Redact(combined));
        }

        string wireMode = CliConfigurationResolver.FormatWireEnum(options.Mode);
        string wireAuth = CliConfigurationResolver.FormatWireEnum(options.Auth);
        string wireApi = CliConfigurationResolver.FormatWireEnum(options.WireApi);
        string providerType = validation.PrimaryProviderType ?? "capi";

        if (options.Mode == LlmInferenceMode.Copilot)
        {
            string? ghToken = CliConfigurationResolver.GetEnvironmentValue(context.Environment, "COPILOT_GITHUB_TOKEN")
                ?? CliConfigurationResolver.GetEnvironmentValue(context.Environment, "GH_TOKEN")
                ?? CliConfigurationResolver.GetEnvironmentValue(context.Environment, "GITHUB_TOKEN");
            string tokenSource = string.IsNullOrWhiteSpace(ghToken) ? "logged-in-user" : "token-configured";
            return new DoctorCheckItemDto(
                "inference.backend",
                PassStatus,
                $"mode={wireMode} auth={wireAuth} wire={wireApi} ({tokenSource}, primary={options.Model}, verifier={options.VerifierModel})");
        }

        if (offline)
        {
            return new DoctorCheckItemDto(
                "inference.backend",
                WarnStatus,
                $"mode={wireMode} type={providerType} auth={wireAuth} wire={wireApi} (static config valid; live probe skipped --offline)");
        }

        string? probeError = await ProbeInferenceEndpointsAsync(options, validation, context, ct).ConfigureAwait(false);
        if (probeError is not null)
        {
            return new DoctorCheckItemDto("inference.backend", FailStatus, context.Redactor.Redact(probeError));
        }

        return new DoctorCheckItemDto(
            "inference.backend",
            PassStatus,
            $"mode={wireMode} type={providerType} auth={wireAuth} wire={wireApi} (token+endpoint verified)");
    }

    private static async Task<string?> ProbeInferenceEndpointsAsync(
        LlmInferenceOptions options,
        InferenceValidationResult validation,
        CliInvocationContext context,
        CancellationToken ct)
    {
        bool needsEntraToken = options.Auth == InferenceAuthMode.EntraId
            || (options.VerifierAuth ?? options.Auth) == InferenceAuthMode.EntraId;
        string? bearerToken = null;

        if (needsEntraToken)
        {
            (string? acquiredToken, string? tokenError) = await TryAcquireEntraBearerTokenAsync(context, ct).ConfigureAwait(false);
            if (tokenError is not null)
            {
                return tokenError;
            }

            bearerToken = acquiredToken;
        }

        string? primaryErr = await SendSingleEndpointProbeAsync(
            options.BaseUrl!,
            validation.PrimaryProviderType!,
            options.Mode,
            options.Auth,
            options.ApiKey,
            options.AzureApiVersion,
            bearerToken,
            context.HttpHandler,
            ct).ConfigureAwait(false);
        if (primaryErr is not null)
        {
            return primaryErr;
        }

        if (HasDistinctVerifierEndpoint(options))
        {
            string verifierUrl = string.IsNullOrWhiteSpace(options.VerifierBaseUrl) ? options.BaseUrl! : options.VerifierBaseUrl;
            InferenceAuthMode verifierAuth = options.VerifierAuth ?? options.Auth;
            string? verifierKey = string.IsNullOrWhiteSpace(options.VerifierApiKey) ? options.ApiKey : options.VerifierApiKey;
            return await SendSingleEndpointProbeAsync(
                verifierUrl,
                validation.VerifierProviderType ?? validation.PrimaryProviderType!,
                options.Mode,
                verifierAuth,
                verifierKey,
                options.AzureApiVersion,
                bearerToken,
                context.HttpHandler,
                ct).ConfigureAwait(false);
        }

        return null;
    }

    private static bool HasDistinctVerifierEndpoint(LlmInferenceOptions options) =>
        (!string.IsNullOrWhiteSpace(options.VerifierBaseUrl)
            && !string.Equals(options.VerifierBaseUrl.Trim().TrimEnd('/'), options.BaseUrl!.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
        || (options.VerifierAuth.HasValue && options.VerifierAuth.Value != options.Auth);

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal endpoint probe helper forwarding validated primary or verifier connection parameters.")]
    private static async Task<string?> SendSingleEndpointProbeAsync(
        string rawBaseUrl,
        string resolvedProviderType,
        LlmInferenceMode mode,
        InferenceAuthMode authMode,
        string? apiKey,
        string? azureApiVersion,
        string? bearerToken,
        HttpMessageHandler? httpHandler,
        CancellationToken ct)
    {
        Uri probeUri = BuildInferenceProbeUri(rawBaseUrl, azureApiVersion, resolvedProviderType);
        using HttpClientWrapper http = CreateHttpClient(httpHandler);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, probeUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            if (authMode == InferenceAuthMode.EntraId && !string.IsNullOrWhiteSpace(bearerToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            }
            else if (authMode == InferenceAuthMode.ApiKey && !string.IsNullOrWhiteSpace(apiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                if (mode == LlmInferenceMode.AzureFoundry)
                {
                    request.Headers.TryAddWithoutValidation("api-key", apiKey);
                }
            }

            using HttpResponseMessage response = await http.Client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return $"Inference endpoint probe returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase ?? "error"}).";
            }

            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return $"Inference endpoint probe failed: {ex.Message}";
        }
    }

    private static async Task<(string? Token, string? Error)> TryAcquireEntraBearerTokenAsync(
        CliInvocationContext context,
        CancellationToken ct)
    {
        try
        {
            TokenCredential credential = context.TokenCredentialOverride ?? CreateDefaultAzureCredential(context.Environment);
            TokenRequestContext requestContext = new([AzureAiScope]);
            AccessToken accessToken = await credential.GetTokenAsync(requestContext, ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(accessToken.Token))
            {
                return (null, $"Entra ID credential returned an empty token for scope '{AzureAiScope}'.");
            }

            context.Redactor.RegisterSecret(accessToken.Token);
            return (accessToken.Token, null);
        }
        catch (Exception ex) when (ex is AuthenticationFailedException or RequestFailedException or InvalidOperationException or OperationCanceledException)
        {
            return (null, $"Entra ID token acquisition failed for scope '{AzureAiScope}': {ex.Message}");
        }
    }

    private static DefaultAzureCredential CreateDefaultAzureCredential(IReadOnlyDictionary<string, string?> environment)
    {
        DefaultAzureCredentialOptions options = new()
        {
            ExcludeInteractiveBrowserCredential = true,
        };

        string? selector = CliConfigurationResolver.GetEnvironmentValue(environment, "AZURE_TOKEN_CREDENTIALS")?.Trim();
        if (string.Equals(selector, "managedidentity", StringComparison.OrdinalIgnoreCase))
        {
            options.ExcludeEnvironmentCredential = true;
            options.ExcludeWorkloadIdentityCredential = true;
            options.ExcludeAzureCliCredential = true;
            options.ExcludeAzureDeveloperCliCredential = true;
            options.ExcludeAzurePowerShellCredential = true;
            options.ExcludeVisualStudioCredential = true;
        }
        else if (string.Equals(selector, "azurecli", StringComparison.OrdinalIgnoreCase))
        {
            options.ExcludeEnvironmentCredential = true;
            options.ExcludeWorkloadIdentityCredential = true;
            options.ExcludeManagedIdentityCredential = true;
            options.ExcludeAzureDeveloperCliCredential = true;
            options.ExcludeAzurePowerShellCredential = true;
            options.ExcludeVisualStudioCredential = true;
        }

        return new DefaultAzureCredential(options);
    }

    private static Uri BuildInferenceProbeUri(string rawBaseUrl, string? rawAzureApiVersion, string resolvedProviderType)
    {
        string trimmedBase = rawBaseUrl.Trim().TrimEnd('/');
        if (string.Equals(resolvedProviderType, InferenceOptionsValidator.OpenAiProviderType, StringComparison.Ordinal))
        {
            string openAiProbe = trimmedBase.EndsWith("/models", StringComparison.OrdinalIgnoreCase)
                ? trimmedBase
                : $"{trimmedBase}/models";
            return new Uri(openAiProbe, UriKind.Absolute);
        }

        string apiVersion = string.IsNullOrWhiteSpace(rawAzureApiVersion)
            ? DefaultAzureApiVersion
            : Uri.EscapeDataString(rawAzureApiVersion.Trim());
        Uri baseUri = new(trimmedBase, UriKind.Absolute);
        bool isProjectRoute = baseUri.AbsolutePath.Contains("/api/projects/", StringComparison.OrdinalIgnoreCase);
        string azureProbe = isProjectRoute
            ? $"{trimmedBase}/models?api-version={apiVersion}"
            : $"{trimmedBase}/openai/models?api-version={apiVersion}";
        return new Uri(azureProbe, UriKind.Absolute);
    }

    private static async Task<DoctorCheckItemDto> CheckTelegramBotApiAsync(
        bool offline,
        CliInvocationContext context,
        CancellationToken ct)
    {
        string? rawBotUsername = context.CliBotUsernameExplicit
            ? context.CliBotUsername
            : CliConfigurationResolver.GetEnvironmentValue(context.Environment, "TELEGRAM__BOTUSERNAME");

        if (string.IsNullOrWhiteSpace(rawBotUsername))
        {
            return new DoctorCheckItemDto(
                "telegram.botapi",
                FailStatus,
                "TELEGRAM__BOTUSERNAME is missing.");
        }

        string botUsername = rawBotUsername.Trim();
        if (!CliConfigurationResolver.IsValidBotUsername(botUsername))
        {
            return new DoctorCheckItemDto(
                "telegram.botapi",
                FailStatus,
                "TELEGRAM__BOTUSERNAME must match '^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$' without a leading '@'.");
        }

        if (offline)
        {
            return new DoctorCheckItemDto(
                "telegram.botapi",
                WarnStatus,
                $"@{botUsername} syntax verified; live Bot API probe skipped (--offline)");
        }

        string? rawBotToken = CliConfigurationResolver.GetEnvironmentValue(context.Environment, "TELEGRAM__BOTTOKEN");
        if (string.IsNullOrWhiteSpace(rawBotToken))
        {
            return new DoctorCheckItemDto(
                "telegram.botapi",
                WarnStatus,
                $"@{botUsername} configured; TELEGRAM__BOTTOKEN not set so live getMe probe skipped");
        }

        string botToken = rawBotToken.Trim();
        context.Redactor.RegisterSecret(botToken);
        if (!TelegramBotTokenSyntaxRegex().IsMatch(botToken))
        {
            return new DoctorCheckItemDto(
                "telegram.botapi",
                FailStatus,
                "TELEGRAM__BOTTOKEN does not match expected '<bot_id>:<secret>' format.");
        }

        return await ProbeTelegramGetMeAndWebhookAsync(botUsername, botToken, context, ct).ConfigureAwait(false);
    }

    private static async Task<DoctorCheckItemDto> ProbeTelegramGetMeAndWebhookAsync(
        string expectedBotUsername,
        string botToken,
        CliInvocationContext context,
        CancellationToken ct)
    {
        using HttpClientWrapper http = CreateHttpClient(context.HttpHandler);
        try
        {
            Uri getMeUri = new($"https://api.telegram.org/bot{botToken}/getMe", UriKind.Absolute);
            using HttpResponseMessage getMeResponse = await http.Client.GetAsync(getMeUri, ct).ConfigureAwait(false);
            if (!getMeResponse.IsSuccessStatusCode)
            {
                return new DoctorCheckItemDto(
                    "telegram.botapi",
                    FailStatus,
                    $"Telegram getMe failed with HTTP {(int)getMeResponse.StatusCode}.");
            }

            string getMeBody = await getMeResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string? getMeValidationError = ValidateTelegramGetMePayload(getMeBody, expectedBotUsername, out bool topicsVerified);
            if (getMeValidationError is not null)
            {
                return new DoctorCheckItemDto("telegram.botapi", FailStatus, context.Redactor.Redact(getMeValidationError));
            }

            string? webhookError = await CheckTelegramWebhookEmptyIfAvailableAsync(http.Client, botToken, ct).ConfigureAwait(false);
            if (webhookError is not null)
            {
                return new DoctorCheckItemDto("telegram.botapi", FailStatus, context.Redactor.Redact(webhookError));
            }

            string topicsDetail = topicsVerified ? "has_topics_enabled=true" : "getMe=ok";
            return new DoctorCheckItemDto(
                "telegram.botapi",
                PassStatus,
                $"@{expectedBotUsername} reachable, webhook=none, {topicsDetail}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new DoctorCheckItemDto(
                "telegram.botapi",
                FailStatus,
                context.Redactor.Redact($"Telegram getMe probe failed: {ex.Message}"));
        }
    }

    private static string? ValidateTelegramGetMePayload(
        string jsonPayload,
        string expectedBotUsername,
        out bool topicsVerified)
    {
        topicsVerified = false;
        using JsonDocument doc = JsonDocument.Parse(jsonPayload);
        JsonElement root = doc.RootElement;

        if (!root.TryGetProperty("ok", out JsonElement okProp) || okProp.ValueKind != JsonValueKind.True)
        {
            return "Telegram getMe returned 'ok: false'.";
        }

        if (!root.TryGetProperty("result", out JsonElement resultProp) || resultProp.ValueKind != JsonValueKind.Object)
        {
            return "Telegram getMe response did not contain a 'result' object.";
        }

        if (resultProp.TryGetProperty("username", out JsonElement usernameProp)
            && usernameProp.ValueKind == JsonValueKind.String)
        {
            string? actualUsername = usernameProp.GetString();
            if (!string.Equals(actualUsername, expectedBotUsername, StringComparison.OrdinalIgnoreCase))
            {
                return $"Telegram getMe username '@{actualUsername}' does not match configured '@{expectedBotUsername}'.";
            }
        }

        if (resultProp.TryGetProperty("has_topics_enabled", out JsonElement topicsProp))
        {
            if (topicsProp.ValueKind == JsonValueKind.False)
            {
                return $"Telegram bot '@{expectedBotUsername}' has 'has_topics_enabled=false'; enable Private-Chat Forum Topics in @BotFather.";
            }

            topicsVerified = topicsProp.ValueKind == JsonValueKind.True;
        }

        return null;
    }

    private static async Task<string?> CheckTelegramWebhookEmptyIfAvailableAsync(
        HttpClient client,
        string botToken,
        CancellationToken ct)
    {
        Uri webhookUri = new($"https://api.telegram.org/bot{botToken}/getWebhookInfo", UriKind.Absolute);
        using HttpResponseMessage response = await client.GetAsync(webhookUri, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("ok", out JsonElement okProp)
            && okProp.ValueKind == JsonValueKind.True
            && doc.RootElement.TryGetProperty("result", out JsonElement resultProp)
            && resultProp.ValueKind == JsonValueKind.Object
            && resultProp.TryGetProperty("url", out JsonElement urlProp)
            && urlProp.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(urlProp.GetString()))
        {
            return "Telegram webhook URL is active; ADR-001 requires zero inbound webhooks (pure outbound long-polling).";
        }

        return null;
    }

    private static void WriteDoctorOutput(
        CliInvocationContext context,
        List<DoctorCheckItemDto> checks,
        bool healthy,
        int exitCode,
        int passedCount,
        int warningCount,
        int failedCount)
    {
        if (context.JsonOutput)
        {
            DoctorJsonResponseDto payload = new(
                Ok: healthy,
                Healthy: healthy,
                ExitCode: exitCode,
                PassedCount: passedCount,
                WarningCount: warningCount,
                FailedCount: failedCount,
                TotalChecks: checks.Count,
                Checks: checks);
            context.Stdout.WriteLine(JsonSerializer.Serialize(payload, CliJsonContext.Default.DoctorJsonResponseDto));
            return;
        }

        context.Stdout.WriteLine("aimed doctor — Operational Readiness Validation");
        foreach (DoctorCheckItemDto check in checks)
        {
            context.Stdout.WriteLine($"  [{check.Status}] {check.Name,-19} {check.Detail}");
        }

        context.Stdout.WriteLine();
        string verdict = healthy ? "HEALTHY" : "UNHEALTHY";
        int nonFailed = passedCount + warningCount;
        context.Stdout.WriteLine(
            $"Result: {verdict} ({nonFailed.ToString(CultureInfo.InvariantCulture)}/{checks.Count.ToString(CultureInfo.InvariantCulture)} checks passed)");
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "HttpClientWrapper transfers ownership and disposes owned handler/client deterministically.")]
    private static HttpClientWrapper CreateHttpClient(HttpMessageHandler? injectedHandler)
    {
        if (injectedHandler is not null)
        {
            HttpClient injectedClient = new(injectedHandler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(15),
            };
            return new HttpClientWrapper(injectedClient, ownedHandler: null);
        }

        SocketsHttpHandler ownedHandler = new()
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        HttpClient client = new(ownedHandler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        return new HttpClientWrapper(client, ownedHandler);
    }

    [GeneratedRegex(@"^\d+:[A-Za-z0-9_-]{6,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TelegramBotTokenSyntaxRegex();

    private sealed class HttpClientWrapper(HttpClient client, SocketsHttpHandler? ownedHandler) : IDisposable
    {
        public HttpClient Client { get; } = client;

        public void Dispose()
        {
            Client.Dispose();
            ownedHandler?.Dispose();
        }
    }
}
