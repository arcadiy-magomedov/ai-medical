using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using AiMedical.Domain.Primitives;
using Microsoft.Data.Sqlite;

namespace AiMedical.Storage.Security;

/// <summary>
/// Manages the 256-bit vault master key, enforces owner-only filesystem ACLs across <c>{DataRoot}</c>,
/// and derives isolated 32-byte HKDF-SHA256 keys for <c>control.db</c>, per-user <c>medical.db</c>,
/// per-user <c>AES-256-GCM</c> blobs, and <c>grounding_cache.db</c> (ADR-002, ADR-007 &amp; ADR-011).
/// </summary>
public sealed class VaultKeyManager : IDisposable
{
    /// <summary>
    /// Environment variable supplying an explicit Base64-encoded 32-byte master key.
    /// </summary>
    public const string MasterKeyEnvironmentVariable = "AIMED__MASTERKEYBASE64";

    /// <summary>
    /// Owner-only master key filename persisted inside <c>{DataRoot}</c> when <see cref="MasterKeyEnvironmentVariable"/> is unset.
    /// </summary>
    public const string MasterKeyFileName = ".master.key";

    /// <summary>
    /// Required symmetric key length in bytes (256 bits).
    /// </summary>
    public const int KeySizeBytes = 32;

    private static ReadOnlySpan<byte> ControlDbSalt => "ai-medical/v1/control-db/salt"u8;
    private static ReadOnlySpan<byte> ControlDbInfo => "ai-medical/v1/control-db"u8;
    private static ReadOnlySpan<byte> GroundingCacheSalt => "ai-medical/v1/grounding-cache/salt"u8;
    private static ReadOnlySpan<byte> GroundingCacheInfo => "ai-medical/v1/grounding-cache"u8;
    private static ReadOnlySpan<byte> MedicalDbSaltPrefix => "ai-medical/v1/medical-db-salt/"u8;
    private static ReadOnlySpan<byte> BlobAeadSaltPrefix => "ai-medical/v1/blob-aead-salt/"u8;

    private readonly ConcurrentDictionary<string, byte[]> _stagedAccountSalts = new(StringComparer.Ordinal);
    private readonly byte[] _masterKey;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="VaultKeyManager"/> class using <c>AIMED__MASTERKEYBASE64</c>
    /// or auto-generating/loading <c>{DataRoot}/.master.key</c> with owner-only OS permissions.
    /// </summary>
    /// <param name="dataRoot">Root vault directory path.</param>
    public VaultKeyManager(string dataRoot)
        : this(dataRoot, explicitMasterKey: null, environmentMasterKeyBase64: Environment.GetEnvironmentVariable(MasterKeyEnvironmentVariable))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="VaultKeyManager"/> class with explicit key material or environment override.
    /// </summary>
    /// <param name="dataRoot">Root vault directory path.</param>
    /// <param name="explicitMasterKey">Optional explicit 32-byte master key buffer.</param>
    /// <param name="environmentMasterKeyBase64">Optional Base64-encoded 32-byte master key from configuration/environment.</param>
    public VaultKeyManager(
        string dataRoot,
        ReadOnlyMemory<byte>? explicitMasterKey,
        string? environmentMasterKeyBase64 = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        DataRoot = Path.GetFullPath(dataRoot.Trim());
        EnsureSecureDirectoryExists(DataRoot);
        EnsureSecureDirectoryExists(Path.Combine(DataRoot, "users"));

        if (explicitMasterKey.HasValue)
        {
            ValidateKeyLength(explicitMasterKey.Value.Span, nameof(explicitMasterKey));
            _masterKey = explicitMasterKey.Value.ToArray();
            return;
        }

        if (!string.IsNullOrWhiteSpace(environmentMasterKeyBase64))
        {
            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(environmentMasterKeyBase64.Trim());
            }
            catch (FormatException ex)
            {
                throw new ArgumentException(
                    $"Environment key '{MasterKeyEnvironmentVariable}' is not valid Base64.",
                    nameof(environmentMasterKeyBase64),
                    ex);
            }

            ValidateKeyLength(decoded, nameof(environmentMasterKeyBase64));
            _masterKey = decoded;
            return;
        }

        _masterKey = LoadOrCreateMasterKeyFile(Path.Combine(DataRoot, MasterKeyFileName));
    }

    /// <summary>
    /// Gets the canonical full path to <c>{DataRoot}</c>.
    /// </summary>
    public string DataRoot { get; }

    /// <summary>
    /// Derives the dedicated 32-byte SQLCipher key for <c>{DataRoot}/control.db</c> via HKDF-SHA256.
    /// </summary>
    /// <returns>A freshly allocated 32-byte key buffer.</returns>
    public ReadOnlyMemory<byte> DeriveControlDatabaseKey()
    {
        ThrowIfDisposed();
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm: _masterKey,
            outputLength: KeySizeBytes,
            salt: ControlDbSalt.ToArray(),
            info: ControlDbInfo.ToArray());
    }

    /// <summary>
    /// Derives the dedicated 32-byte SQLCipher key for <c>{DataRoot}/reference/grounding_cache.db</c> via HKDF-SHA256.
    /// </summary>
    /// <returns>A freshly allocated 32-byte key buffer.</returns>
    public ReadOnlyMemory<byte> DeriveGroundingCacheDatabaseKey()
    {
        ThrowIfDisposed();
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm: _masterKey,
            outputLength: KeySizeBytes,
            salt: GroundingCacheSalt.ToArray(),
            info: GroundingCacheInfo.ToArray());
    }

    /// <summary>
    /// Derives a tenant-isolated 32-byte SQLCipher key for <c>{DataRoot}/users/{userId}/medical.db</c>, resolving
    /// <c>control.db.accounts.vault_kdf_salt</c> when present and falling back deterministically to <paramref name="userId"/> UTF-8 bytes only when empty/absent.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <returns>A freshly allocated 32-byte key buffer isolated to <paramref name="userId"/>.</returns>
    public ReadOnlyMemory<byte> DeriveMedicalDatabaseKey(Guid userId)
    {
        ThrowIfDisposed();
        string canonicalUserId = ValidateAndFormatUuidV7(userId, nameof(userId));
        byte[]? resolvedSalt = TryResolveAccountKdfSalt(canonicalUserId);
        try
        {
            return DeriveMedicalDatabaseKeyCore(
                canonicalUserId,
                resolvedSalt is null ? ReadOnlySpan<byte>.Empty : resolvedSalt);
        }
        finally
        {
            if (resolvedSalt is not null)
            {
                CryptographicOperations.ZeroMemory(resolvedSalt);
            }
        }
    }

    /// <summary>
    /// Derives a tenant-isolated 32-byte SQLCipher key for <c>{DataRoot}/users/{userId}/medical.db</c> bound to an optional
    /// per-account 32-byte <paramref name="accountKdfSalt"/> (falling back deterministically to <paramref name="userId"/> UTF-8 bytes only when empty).
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="accountKdfSalt">Optional 32-byte per-account KDF salt from <c>control.db.accounts.vault_kdf_salt</c>, or empty for legacy fallback.</param>
    /// <returns>A freshly allocated 32-byte key buffer isolated to <paramref name="userId"/> and <paramref name="accountKdfSalt"/>.</returns>
    public ReadOnlyMemory<byte> DeriveMedicalDatabaseKey(Guid userId, ReadOnlySpan<byte> accountKdfSalt)
    {
        ThrowIfDisposed();
        string canonicalUserId = ValidateAndFormatUuidV7(userId, nameof(userId));
        ValidateOptionalAccountSalt(accountKdfSalt, nameof(accountKdfSalt));
        return DeriveMedicalDatabaseKeyCore(canonicalUserId, accountKdfSalt);
    }

    /// <summary>
    /// Derives a tenant-isolated 32-byte <c>AES-256-GCM</c> key for <c>{DataRoot}/users/{userId}/blobs/{blobId}.enc</c>, resolving
    /// <c>control.db.accounts.vault_kdf_salt</c> when present and falling back deterministically to <paramref name="userId"/> UTF-8 bytes only when empty/absent.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <returns>A freshly allocated 32-byte AEAD key buffer isolated to <paramref name="userId"/>.</returns>
    public ReadOnlyMemory<byte> DeriveBlobEncryptionKey(Guid userId)
    {
        ThrowIfDisposed();
        string canonicalUserId = ValidateAndFormatUuidV7(userId, nameof(userId));
        byte[]? resolvedSalt = TryResolveAccountKdfSalt(canonicalUserId);
        try
        {
            return DeriveBlobEncryptionKeyCore(
                canonicalUserId,
                resolvedSalt is null ? ReadOnlySpan<byte>.Empty : resolvedSalt);
        }
        finally
        {
            if (resolvedSalt is not null)
            {
                CryptographicOperations.ZeroMemory(resolvedSalt);
            }
        }
    }

    /// <summary>
    /// Derives a tenant-isolated 32-byte <c>AES-256-GCM</c> key for <c>{DataRoot}/users/{userId}/blobs/{blobId}.enc</c> bound to an optional
    /// per-account 32-byte <paramref name="accountKdfSalt"/> (falling back deterministically to <paramref name="userId"/> UTF-8 bytes only when empty).
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="accountKdfSalt">Optional 32-byte per-account KDF salt from <c>control.db.accounts.vault_kdf_salt</c>, or empty for legacy fallback.</param>
    /// <returns>A freshly allocated 32-byte AEAD key buffer isolated to <paramref name="userId"/> and <paramref name="accountKdfSalt"/>.</returns>
    public ReadOnlyMemory<byte> DeriveBlobEncryptionKey(Guid userId, ReadOnlySpan<byte> accountKdfSalt)
    {
        ThrowIfDisposed();
        string canonicalUserId = ValidateAndFormatUuidV7(userId, nameof(userId));
        ValidateOptionalAccountSalt(accountKdfSalt, nameof(accountKdfSalt));
        return DeriveBlobEncryptionKeyCore(canonicalUserId, accountKdfSalt);
    }

    /// <summary>
    /// Stages a newly generated 32-byte per-account KDF salt in memory prior to committing <c>control.db.accounts</c>.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="accountKdfSalt">32-byte per-account KDF salt.</param>
    public void StageAccountSalt(Guid userId, ReadOnlySpan<byte> accountKdfSalt)
    {
        ThrowIfDisposed();
        string canonicalUserId = ValidateAndFormatUuidV7(userId, nameof(userId));
        ValidateKeyLength(accountKdfSalt, nameof(accountKdfSalt));
        byte[] copy = accountKdfSalt.ToArray();
        _ = _stagedAccountSalts.AddOrUpdate(
            canonicalUserId,
            copy,
            (_, previous) =>
            {
                CryptographicOperations.ZeroMemory(previous);
                return copy;
            });
    }

    /// <summary>
    /// Zeroes and removes any in-memory staged account KDF salt for <paramref name="userId"/>.
    /// </summary>
    /// <param name="userId">Tenant identifier.</param>
    public void ClearStagedAccountSalt(Guid userId)
    {
        if (!UuidV7.IsUuidV7(userId))
        {
            return;
        }

        string canonicalUserId = UuidV7.FormatCanonical(userId);
        if (_stagedAccountSalts.TryRemove(canonicalUserId, out byte[]? removed))
        {
            CryptographicOperations.ZeroMemory(removed);
        }
    }

    /// <summary>
    /// Generates a cryptographically random 32-byte per-account KDF salt for <c>control.db.accounts.vault_kdf_salt</c>.
    /// </summary>
    /// <returns>32 bytes of CSPRNG key derivation salt.</returns>
    public static ReadOnlyMemory<byte> GenerateAccountSalt() =>
        RandomNumberGenerator.GetBytes(KeySizeBytes);

    /// <summary>
    /// Gets the full path to <c>{DataRoot}/control.db</c>.
    /// </summary>
    /// <returns>Canonical file path for <c>control.db</c>.</returns>
    public string GetControlDatabasePath() => Path.Combine(DataRoot, "control.db");

    /// <summary>
    /// Gets the full path to <c>{DataRoot}/reference/grounding_cache.db</c>, ensuring the <c>reference</c> directory exists securely.
    /// </summary>
    /// <returns>Canonical file path for <c>grounding_cache.db</c>.</returns>
    public string GetGroundingCacheDatabasePath()
    {
        string referenceDirectory = Path.Combine(DataRoot, "reference");
        EnsureSecureDirectoryExists(referenceDirectory);
        return Path.Combine(referenceDirectory, "grounding_cache.db");
    }

    /// <summary>
    /// Provisions <c>{DataRoot}/users/{userId}</c> and <c>{DataRoot}/users/{userId}/blobs</c> with owner-only OS ACLs.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <returns>Full path to the provisioned user vault directory.</returns>
    public string ProvisionUserVaultDirectories(Guid userId)
    {
        string userVaultDir = GetUserVaultDirectoryPath(userId);
        EnsureSecureDirectoryExists(userVaultDir);
        string blobsDir = Path.Combine(userVaultDir, "blobs");
        EnsureSecureDirectoryExists(blobsDir);
        return userVaultDir;
    }

    /// <summary>
    /// Resolves and validates <c>{DataRoot}/users/{userId}</c>, rejecting non-UUIDv7 identifiers and path traversal.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <returns>Verified full directory path inside <c>{DataRoot}/users</c>.</returns>
    public string GetUserVaultDirectoryPath(Guid userId)
    {
        string canonicalUserId = ValidateAndFormatUuidV7(userId, nameof(userId));
        string usersRoot = Path.GetFullPath(Path.Combine(DataRoot, "users"));
        string candidate = Path.GetFullPath(Path.Combine(usersRoot, canonicalUserId));
        EnsureUnderDirectoryBoundary(usersRoot, candidate);
        return candidate;
    }

    /// <summary>
    /// Resolves and validates <c>{DataRoot}/users/{userId}/medical.db</c>.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <returns>Verified full path to the user's SQLCipher <c>medical.db</c> file.</returns>
    public string GetUserMedicalDatabasePath(Guid userId)
    {
        string userDir = ProvisionUserVaultDirectories(userId);
        string dbPath = Path.GetFullPath(Path.Combine(userDir, "medical.db"));
        EnsureUnderDirectoryBoundary(userDir, dbPath);
        return dbPath;
    }

    /// <summary>
    /// Resolves and validates <c>{DataRoot}/users/{userId}/blobs/{blobId}.enc</c> with strict UUIDv7 and path-traversal checks.
    /// </summary>
    /// <param name="userId">Canonical UUIDv7 tenant identifier.</param>
    /// <param name="blobId">Canonical UUIDv7 blob identifier.</param>
    /// <returns>Verified full path to the encrypted blob file.</returns>
    public string GetEncryptedBlobFilePath(Guid userId, Guid blobId)
    {
        string userDir = ProvisionUserVaultDirectories(userId);
        string canonicalBlobId = ValidateAndFormatUuidV7(blobId, nameof(blobId));
        string blobsRoot = Path.GetFullPath(Path.Combine(userDir, "blobs"));
        string blobPath = Path.GetFullPath(Path.Combine(blobsRoot, $"{canonicalBlobId}.enc"));
        EnsureUnderDirectoryBoundary(blobsRoot, blobPath);
        return blobPath;
    }

    /// <summary>
    /// Ensures <paramref name="directoryPath"/> exists and enforces owner-only permissions (<c>0700</c> on Unix; current-user + SYSTEM protected DACL on Windows).
    /// </summary>
    /// <param name="directoryPath">Target directory path.</param>
    public static void EnsureSecureDirectoryExists(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        string fullPath = Path.GetFullPath(directoryPath);

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            else
            {
                File.SetUnixFileMode(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            return;
        }

        Directory.CreateDirectory(fullPath);
        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsDirectoryAcl(fullPath);
        }
    }

    /// <summary>
    /// Enforces owner-only permissions on <paramref name="filePath"/> (<c>0600</c> on Unix; current-user + SYSTEM protected DACL on Windows).
    /// </summary>
    /// <param name="filePath">Target existing file path.</param>
    public static void EnforceRestrictiveFilePermissions(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            return;
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsFileAcl(fullPath);
        }
    }

    /// <summary>
    /// Zeroes in-memory master key bytes when disposed.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (KeyValuePair<string, byte[]> entry in _stagedAccountSalts)
        {
            if (_stagedAccountSalts.TryRemove(entry.Key, out byte[]? saltBytes))
            {
                CryptographicOperations.ZeroMemory(saltBytes);
            }
        }

        CryptographicOperations.ZeroMemory(_masterKey);
        _disposed = true;
    }

    private ReadOnlyMemory<byte> DeriveMedicalDatabaseKeyCore(string canonicalUserId, ReadOnlySpan<byte> accountKdfSalt)
    {
        byte[] salt = BuildScopedSalt(MedicalDbSaltPrefix, canonicalUserId, accountKdfSalt);
        byte[] info = Encoding.UTF8.GetBytes($"ai-medical/v1/medical-db/{canonicalUserId}");
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, _masterKey, KeySizeBytes, salt, info);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
        }
    }

    private ReadOnlyMemory<byte> DeriveBlobEncryptionKeyCore(string canonicalUserId, ReadOnlySpan<byte> accountKdfSalt)
    {
        byte[] salt = BuildScopedSalt(BlobAeadSaltPrefix, canonicalUserId, accountKdfSalt);
        byte[] info = Encoding.UTF8.GetBytes($"ai-medical/v1/blob-aead/{canonicalUserId}");
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, _masterKey, KeySizeBytes, salt, info);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
        }
    }

    private static byte[] BuildScopedSalt(
        ReadOnlySpan<byte> domainPrefixUtf8,
        string canonicalUserId,
        ReadOnlySpan<byte> accountKdfSalt)
    {
        if (accountKdfSalt.IsEmpty)
        {
            int userIdByteCount = Encoding.UTF8.GetByteCount(canonicalUserId);
            byte[] legacySalt = new byte[domainPrefixUtf8.Length + userIdByteCount];
            domainPrefixUtf8.CopyTo(legacySalt);
            _ = Encoding.UTF8.GetBytes(canonicalUserId, legacySalt.AsSpan(domainPrefixUtf8.Length));
            return legacySalt;
        }

        byte[] salted = new byte[domainPrefixUtf8.Length + accountKdfSalt.Length];
        domainPrefixUtf8.CopyTo(salted);
        accountKdfSalt.CopyTo(salted.AsSpan(domainPrefixUtf8.Length));
        return salted;
    }

    private byte[]? TryResolveAccountKdfSalt(string canonicalUserId)
    {
        byte[]? persistedSalt = TryReadPersistedAccountSalt(canonicalUserId);
        if (persistedSalt is not null)
        {
            return persistedSalt;
        }

        return _stagedAccountSalts.TryGetValue(canonicalUserId, out byte[]? staged)
            ? staged.ToArray()
            : null;
    }

    private byte[]? TryReadPersistedAccountSalt(string canonicalUserId)
    {
        string controlDbPath = GetControlDatabasePath();
        if (!File.Exists(controlDbPath))
        {
            return null;
        }

        FileInfo fileInfo = new(controlDbPath);
        if (!fileInfo.Exists || fileInfo.Length == 0)
        {
            return null;
        }

        SqlCipherConnectionFactory.EnsureInitialized();
        byte[] controlKey = DeriveControlDatabaseKey().ToArray();
        try
        {
            string rawHexKeySpec = $"x'{Convert.ToHexStringLower(controlKey)}'";
            return QueryAccountSaltFromControlDb(controlDbPath, rawHexKeySpec, canonicalUserId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(controlKey);
        }
    }

    private static byte[]? QueryAccountSaltFromControlDb(
        string controlDbPath,
        string rawHexKeySpec,
        string canonicalUserId)
    {
        try
        {
            return ExecuteControlDbSaltQuery(controlDbPath, rawHexKeySpec, canonicalUserId, SqliteOpenMode.ReadWrite);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 8 or 14)
        {
            return TryFallbackReadOnlySaltQuery(controlDbPath, rawHexKeySpec, canonicalUserId);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            return null;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 26)
        {
            throw new CryptographicException("SQLCipher key authentication failed while resolving account KDF salt from control.db.", ex);
        }
    }

    private static byte[]? TryFallbackReadOnlySaltQuery(
        string controlDbPath,
        string rawHexKeySpec,
        string canonicalUserId)
    {
        try
        {
            return ExecuteControlDbSaltQuery(controlDbPath, rawHexKeySpec, canonicalUserId, SqliteOpenMode.ReadOnly);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 1 or 8 or 14)
        {
            return null;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 26)
        {
            throw new CryptographicException("SQLCipher key authentication failed while resolving account KDF salt from control.db.", ex);
        }
    }

    private static byte[]? ExecuteControlDbSaltQuery(
        string controlDbPath,
        string rawHexKeySpec,
        string canonicalUserId,
        SqliteOpenMode openMode)
    {
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = controlDbPath,
            Mode = openMode,
            Pooling = false,
            Password = rawHexKeySpec,
        };

        using SqliteConnection connection = new(builder.ToString());
        connection.Open();
        using (SqliteCommand pragmaCmd = connection.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA cipher_memory_security = ON; PRAGMA temp_store = MEMORY; PRAGMA busy_timeout = 5000; PRAGMA query_only = ON;";
            pragmaCmd.ExecuteNonQuery();
        }

        using SqliteCommand selectCmd = connection.CreateCommand();
        selectCmd.CommandText = "SELECT vault_kdf_salt FROM accounts WHERE user_id = $user_id;";
        selectCmd.Parameters.AddWithValue("$user_id", canonicalUserId);
        object? scalar = selectCmd.ExecuteScalar();
        return scalar is byte[] { Length: KeySizeBytes } salt ? salt : null;
    }

    private static void ValidateOptionalAccountSalt(ReadOnlySpan<byte> accountKdfSalt, string paramName)
    {
        if (!accountKdfSalt.IsEmpty && accountKdfSalt.Length != KeySizeBytes)
        {
            throw new ArgumentException($"Per-account KDF salt must be empty or exactly {KeySizeBytes} bytes.", paramName);
        }
    }

    internal static string ValidateAndFormatUuidV7(Guid id, string paramName)
    {
        if (!UuidV7.IsUuidV7(id))
        {
            throw new ArgumentException("Identifier must be a valid non-empty RFC 9562 version 7 UUID.", paramName);
        }

        string formatted = UuidV7.FormatCanonical(id);
        if (!UuidV7.TryParseCanonicalUuidV7(formatted, out _))
        {
            throw new ArgumentException("Identifier failed canonical lowercase 36-character UUIDv7 validation.", paramName);
        }

        return formatted;
    }

    private static void ValidateKeyLength(ReadOnlySpan<byte> keyBytes, string paramName)
    {
        if (keyBytes.Length != KeySizeBytes)
        {
            throw new ArgumentException($"Vault master key must be exactly {KeySizeBytes} bytes.", paramName);
        }
    }

    private static void EnsureUnderDirectoryBoundary(string normalizedParentDir, string normalizedChildPath)
    {
        string prefix = normalizedParentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!normalizedChildPath.StartsWith(prefix, comparison))
        {
            throw new UnauthorizedAccessException("Resolved vault path escaped expected tenant directory boundary.");
        }
    }

    private static byte[] LoadOrCreateMasterKeyFile(string keyFilePath)
    {
        if (File.Exists(keyFilePath))
        {
            EnforceRestrictiveFilePermissions(keyFilePath);
            byte[] existing = File.ReadAllBytes(keyFilePath);
            if (existing.Length == KeySizeBytes)
            {
                return existing;
            }

            string trimmed = Encoding.ASCII.GetString(existing).Trim();
            byte[] decoded = Convert.FromBase64String(trimmed);
            CryptographicOperations.ZeroMemory(existing);
            ValidateKeyLength(decoded, nameof(keyFilePath));
            return decoded;
        }

        byte[] generated = RandomNumberGenerator.GetBytes(KeySizeBytes);
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using (FileStream stream = new(keyFilePath, options))
            {
                stream.Write(generated);
                stream.Flush(flushToDisk: true);
            }

            EnforceRestrictiveFilePermissions(keyFilePath);
            return generated;
        }
        catch (IOException) when (File.Exists(keyFilePath))
        {
            CryptographicOperations.ZeroMemory(generated);
            EnforceRestrictiveFilePermissions(keyFilePath);
            byte[] raced = File.ReadAllBytes(keyFilePath);
            ValidateKeyLength(raced, nameof(keyFilePath));
            return raced;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyWindowsDirectoryAcl(string directoryPath)
    {
        using WindowsIdentity currentIdentity = WindowsIdentity.GetCurrent();
        SecurityIdentifier? ownerSid = currentIdentity.User;
        if (ownerSid is null)
        {
            return;
        }

        SecurityIdentifier systemSid = new(WellKnownSidType.LocalSystemSid, domainSid: null);
        DirectoryInfo directoryInfo = new(directoryPath);
        DirectorySecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(ownerSid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        directoryInfo.SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyWindowsFileAcl(string filePath)
    {
        using WindowsIdentity currentIdentity = WindowsIdentity.GetCurrent();
        SecurityIdentifier? ownerSid = currentIdentity.User;
        if (ownerSid is null)
        {
            return;
        }

        SecurityIdentifier systemSid = new(WellKnownSidType.LocalSystemSid, domainSid: null);
        FileInfo fileInfo = new(filePath);
        FileSecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(ownerSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        fileInfo.SetAccessControl(security);
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(_disposed, this);
}
