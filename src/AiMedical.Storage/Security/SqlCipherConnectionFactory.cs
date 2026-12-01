using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace AiMedical.Storage.Security;

/// <summary>
/// Opens SQLCipher 4 encrypted <see cref="SqliteConnection"/> instances backed by <c>SQLitePCLRaw.bundle_e_sqlcipher</c>,
/// applying deterministic raw-hex encryption keys, foreign-key enforcement, WAL journaling, memory-only temp store, and busy timeouts.
/// </summary>
public sealed class SqlCipherConnectionFactory
{
    private const string PostKeyPragmasSql = """
        PRAGMA cipher_memory_security = ON;
        PRAGMA temp_store = MEMORY;
        PRAGMA secure_delete = ON;
        PRAGMA foreign_keys = ON;
        PRAGMA journal_mode = WAL;
        PRAGMA synchronous = FULL;
        PRAGMA busy_timeout = 5000;
        PRAGMA cell_size_check = ON;
        """;

    private static int _sqlCipherInitialized;
    private readonly VaultKeyManager _keyManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlCipherConnectionFactory"/> class bound to <paramref name="keyManager"/>.
    /// </summary>
    /// <param name="keyManager">Vault key manager supplying HKDF-derived 32-byte database keys and paths.</param>
    public SqlCipherConnectionFactory(VaultKeyManager keyManager)
    {
        ArgumentNullException.ThrowIfNull(keyManager);
        EnsureInitialized();
        _keyManager = keyManager;
    }

    /// <summary>
    /// Gets the bound <see cref="VaultKeyManager"/>.
    /// </summary>
    public VaultKeyManager KeyManager => _keyManager;

    /// <summary>
    /// Idempotently initializes the native SQLCipher 4 provider via <see cref="Batteries_V2.Init"/>.
    /// </summary>
    public static void EnsureInitialized()
    {
        if (Volatile.Read(ref _sqlCipherInitialized) == 1)
        {
            return;
        }

        Batteries_V2.Init();
        Volatile.Write(ref _sqlCipherInitialized, 1);
    }

    /// <summary>
    /// Opens an encrypted SQLCipher connection to <c>{DataRoot}/control.db</c>.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An open, configured <see cref="SqliteConnection"/>.</returns>
    public Task<SqliteConnection> OpenControlConnectionAsync(CancellationToken ct)
    {
        string dbPath = _keyManager.GetControlDatabasePath();
        ReadOnlyMemory<byte> key = _keyManager.DeriveControlDatabaseKey();
        return OpenEncryptedConnectionAsync(dbPath, key, ct);
    }

    /// <summary>
    /// Opens a tenant-isolated encrypted SQLCipher connection to <c>{DataRoot}/users/{userId}/medical.db</c>,
    /// resolving <c>control.db.accounts.vault_kdf_salt</c> automatically when present.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An open, configured <see cref="SqliteConnection"/>.</returns>
    public async Task<SqliteConnection> OpenMedicalVaultConnectionAsync(Guid userId, CancellationToken ct)
    {
        string dbPath = _keyManager.GetUserMedicalDatabasePath(userId);
        byte[] keyBytes = _keyManager.DeriveMedicalDatabaseKey(userId).ToArray();
        try
        {
            return await OpenEncryptedConnectionAsync(dbPath, keyBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    /// <summary>
    /// Opens a tenant-isolated encrypted SQLCipher connection to <c>{DataRoot}/users/{userId}/medical.db</c>
    /// using an explicit per-account <paramref name="accountKdfSalt"/> (or legacy fallback when empty).
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="accountKdfSalt">Optional 32-byte per-account KDF salt.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An open, configured <see cref="SqliteConnection"/>.</returns>
    public async Task<SqliteConnection> OpenMedicalVaultConnectionAsync(
        Guid userId,
        ReadOnlyMemory<byte> accountKdfSalt,
        CancellationToken ct)
    {
        string dbPath = _keyManager.GetUserMedicalDatabasePath(userId);
        byte[] keyBytes = _keyManager.DeriveMedicalDatabaseKey(userId, accountKdfSalt.Span).ToArray();
        try
        {
            return await OpenEncryptedConnectionAsync(dbPath, keyBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    /// <summary>
    /// Opens a tenant-isolated encrypted SQLCipher connection to <c>{DataRoot}/users/{userId}/medical.db</c> in strict <c>PRAGMA query_only = ON</c> read-only mode.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An open, query-only <see cref="SqliteConnection"/> that physically rejects writes.</returns>
    public async Task<SqliteConnection> OpenReadOnlyMedicalVaultConnectionAsync(Guid userId, CancellationToken ct)
    {
        SqliteConnection connection = await OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        try
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA query_only = ON;";
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Opens an encrypted SQLCipher connection to <c>{DataRoot}/reference/grounding_cache.db</c>.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An open, configured <see cref="SqliteConnection"/>.</returns>
    public Task<SqliteConnection> OpenGroundingCacheConnectionAsync(CancellationToken ct)
    {
        string dbPath = _keyManager.GetGroundingCacheDatabasePath();
        ReadOnlyMemory<byte> key = _keyManager.DeriveGroundingCacheDatabaseKey();
        return OpenEncryptedConnectionAsync(dbPath, key, ct);
    }

    /// <summary>
    /// Opens an encrypted SQLCipher connection to <paramref name="databasePath"/> using an explicit 32-byte raw key.
    /// </summary>
    /// <param name="databasePath">Target SQLite database file path.</param>
    /// <param name="keyBytes">32-byte raw encryption key converted to a SQLCipher <c>x'...'</c> raw hex specification.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An open, verified <see cref="SqliteConnection"/>.</returns>
    public static async Task<SqliteConnection> OpenEncryptedConnectionAsync(
        string databasePath,
        ReadOnlyMemory<byte> keyBytes,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (keyBytes.Length != VaultKeyManager.KeySizeBytes)
        {
            throw new ArgumentException($"SQLCipher raw key must be exactly {VaultKeyManager.KeySizeBytes} bytes.", nameof(keyBytes));
        }

        EnsureInitialized();

        string fullPath = Path.GetFullPath(databasePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            VaultKeyManager.EnsureSecureDirectoryExists(directory);
        }

        string rawHexKeySpec = $"x'{Convert.ToHexStringLower(keyBytes.Span)}'";
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            Password = rawHexKeySpec,
        };

        SqliteConnection connection = new(builder.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            VaultKeyManager.EnforceRestrictiveFilePermissions(fullPath);

            using (SqliteCommand pragmaCmd = connection.CreateCommand())
            {
                pragmaCmd.CommandText = PostKeyPragmasSql;
                await pragmaCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using (SqliteCommand verifyCmd = connection.CreateCommand())
            {
                verifyCmd.CommandText = "SELECT count(*) FROM sqlite_schema;";
                _ = await verifyCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            }

            return connection;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 26)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new CryptographicException("SQLCipher key authentication failed or database header is invalid.", ex);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal async Task RekeyMedicalVaultIfLegacyAsync(
        Guid userId,
        ReadOnlyMemory<byte> accountKdfSalt,
        CancellationToken ct)
    {
        if (accountKdfSalt.IsEmpty)
        {
            return;
        }

        string userDir = _keyManager.GetUserVaultDirectoryPath(userId);
        string dbPath = Path.Combine(userDir, "medical.db");
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            return;
        }

        byte[] saltedKey = _keyManager.DeriveMedicalDatabaseKey(userId, accountKdfSalt.Span).ToArray();
        byte[] legacyKey = _keyManager.DeriveMedicalDatabaseKey(userId, ReadOnlySpan<byte>.Empty).ToArray();
        try
        {
            if (await CanOpenWithKeyAsync(dbPath, saltedKey, ct).ConfigureAwait(false))
            {
                return;
            }

            await RekeyDatabaseInPlaceAsync(dbPath, legacyKey, saltedKey, ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(saltedKey);
            CryptographicOperations.ZeroMemory(legacyKey);
        }
    }

    private static async Task<bool> CanOpenWithKeyAsync(
        string dbPath,
        byte[] candidateKey,
        CancellationToken ct)
    {
        try
        {
            SqliteConnection existing = await OpenEncryptedConnectionAsync(dbPath, candidateKey, ct).ConfigureAwait(false);
            await existing.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static async Task RekeyDatabaseInPlaceAsync(
        string dbPath,
        byte[] currentKey,
        byte[] targetKey,
        CancellationToken ct)
    {
        string tempExportPath = $"{dbPath}.rekey";
        DeleteDatabaseWithSidecars(tempExportPath);

        try
        {
            SqliteConnection legacyConn = await OpenEncryptedConnectionAsync(dbPath, currentKey, ct).ConfigureAwait(false);
            await using (legacyConn.ConfigureAwait(false))
            {
                using (SqliteCommand attachCmd = legacyConn.CreateCommand())
                {
                    attachCmd.CommandText = "ATTACH DATABASE $target_path AS rekeyed KEY $target_key;";
                    attachCmd.Parameters.AddWithValue("$target_path", tempExportPath);
                    attachCmd.Parameters.AddWithValue("$target_key", $"x'{Convert.ToHexStringLower(targetKey)}'");
                    await attachCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                using (SqliteCommand exportCmd = legacyConn.CreateCommand())
                {
                    exportCmd.CommandText = "SELECT sqlcipher_export('rekeyed');";
                    _ = await exportCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                }

                using SqliteCommand detachCmd = legacyConn.CreateCommand();
                detachCmd.CommandText = "DETACH DATABASE rekeyed;";
                await detachCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            VaultKeyManager.EnforceRestrictiveFilePermissions(tempExportPath);
            DeleteSidecarsOnly(dbPath);
            File.Move(tempExportPath, dbPath, overwrite: true);
            VaultKeyManager.EnforceRestrictiveFilePermissions(dbPath);
        }
        finally
        {
            DeleteDatabaseWithSidecars(tempExportPath);
        }
    }

    private static void DeleteDatabaseWithSidecars(string basePath)
    {
        if (File.Exists(basePath))
        {
            File.Delete(basePath);
        }

        DeleteSidecarsOnly(basePath);
    }

    private static void DeleteSidecarsOnly(string basePath)
    {
        ReadOnlySpan<string> suffixes = ["-wal", "-shm", "-journal"];
        foreach (string suffix in suffixes)
        {
            string sidecar = basePath + suffix;
            if (File.Exists(sidecar))
            {
                File.Delete(sidecar);
            }
        }
    }
}
