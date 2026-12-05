using AiMedical.Bot.Host.Configuration;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.Hosting;

/// <summary>
/// Performs idempotent SQLCipher vault directory and <c>control.db</c> / <c>grounding_cache.db</c> schema initialization
/// at startup while preserving existing persistent <c>--data-root</c> vaults across service restarts and OS reinstalls (ADR-011).
/// </summary>
internal sealed class BotHostStartupInitializer
{
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly IOptions<AiMedHostOptions> _hostOptions;
    private readonly TimeProvider _timeProvider;
    private int _migrationsCompleted;

    /// <summary>
    /// Initializes a new instance of the <see cref="BotHostStartupInitializer"/> class.
    /// </summary>
    /// <param name="connectionFactory">SQLCipher connection factory bound to <c>{DataRoot}</c>.</param>
    /// <param name="hostOptions">Validated host options.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    public BotHostStartupInitializer(
        SqlCipherConnectionFactory connectionFactory,
        IOptions<AiMedHostOptions> hostOptions,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(hostOptions);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _connectionFactory = connectionFactory;
        _hostOptions = hostOptions;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Ensures <c>{DataRoot}</c> directories exist with owner-only ACLs and applies idempotent SQLCipher schema migrations.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the startup initialization operation.</returns>
    public async Task InitializeAsync(CancellationToken ct)
    {
        AiMedHostOptions options = _hostOptions.Value;
        if (!options.CopilotTelemetryDisabled)
        {
            throw new InvalidOperationException("COPILOT_TELEMETRY_DISABLED must evaluate to 'true' or '1'.");
        }

        VaultKeyManager.EnsureSecureDirectoryExists(_connectionFactory.KeyManager.DataRoot);
        VaultKeyManager.EnsureSecureDirectoryExists(Path.Combine(_connectionFactory.KeyManager.DataRoot, "users"));
        VaultKeyManager.EnsureSecureDirectoryExists(Path.Combine(_connectionFactory.KeyManager.DataRoot, "runtime"));
        VaultKeyManager.EnsureSecureDirectoryExists(options.CopilotStateDirectory);
        EnsureReadOnlyEmptyJailDirectoryExists(options.EmptyJailDirectory);
        _ = TerminologyBundle.Default.BundleVersion;

        if (Interlocked.Exchange(ref _migrationsCompleted, 1) == 1)
        {
            return;
        }

        await ControlPlaneSchemaMigrator
            .MigrateAsync(_connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        SqliteConnection groundingConnection = await _connectionFactory
            .OpenGroundingCacheConnectionAsync(ct)
            .ConfigureAwait(false);
        await using (groundingConnection.ConfigureAwait(false))
        {
            await MedicalVaultSchemaMigrator
                .MigrateGroundingCacheAsync(groundingConnection, _timeProvider, ct)
                .ConfigureAwait(false);
        }

        await MigrateExistingUserVaultsAsync(ct).ConfigureAwait(false);
    }

    private async Task MigrateExistingUserVaultsAsync(CancellationToken ct)
    {
        string usersRoot = Path.Combine(_connectionFactory.KeyManager.DataRoot, "users");
        if (!Directory.Exists(usersRoot))
        {
            return;
        }

        foreach (string userDir in Directory.EnumerateDirectories(usersRoot))
        {
            string folderName = Path.GetFileName(userDir);
            if (!UuidV7.TryParseCanonicalUuidV7(folderName, out Guid userId))
            {
                continue;
            }

            string medicalDbPath = Path.Combine(userDir, "medical.db");
            if (!File.Exists(medicalDbPath))
            {
                continue;
            }

            _connectionFactory.KeyManager.ProvisionUserVaultDirectories(userId);
            SqliteConnection userConnection = await _connectionFactory
                .OpenMedicalVaultConnectionAsync(userId, ct)
                .ConfigureAwait(false);
            await using (userConnection.ConfigureAwait(false))
            {
                await MedicalVaultSchemaMigrator
                    .MigrateAsync(userConnection, _timeProvider, ct)
                    .ConfigureAwait(false);
            }
        }
    }

    private static void EnsureReadOnlyEmptyJailDirectoryExists(string emptyJailDirectory)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            const UnixFileMode readOnlyOwnerDirMode = UnixFileMode.UserRead | UnixFileMode.UserExecute;
            if (!Directory.Exists(emptyJailDirectory))
            {
                Directory.CreateDirectory(emptyJailDirectory, readOnlyOwnerDirMode);
            }
            else
            {
                File.SetUnixFileMode(emptyJailDirectory, readOnlyOwnerDirMode);
            }

            return;
        }

        VaultKeyManager.EnsureSecureDirectoryExists(emptyJailDirectory);
    }
}
