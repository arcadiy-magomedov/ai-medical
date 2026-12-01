using System.Security.Cryptography;
using System.Text;
using AiMedical.Domain.Ports;
using AiMedical.Storage.Security;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// Persists clinical document uploads strictly as per-user <c>AES-256-GCM</c> encrypted <c>AIMB</c> v1 envelopes
/// at <c>{DataRoot}/users/{user_id}/blobs/{blob_id}.enc</c> with zero unencrypted bytes ever written to disk (ADR-002 &amp; ADR-007).
/// </summary>
public sealed class AesGcmEncryptedBlobStore : IEncryptedBlobStore
{
    /// <summary>
    /// Maximum supported plaintext document upload size (20 MiB).
    /// </summary>
    public const int MaxPlaintextBlobBytes = 20 * 1024 * 1024;

    private const byte EnvelopeFormatVersion = 0x01;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const int HeaderSizeBytes = 4 + 1 + NonceSizeBytes + TagSizeBytes;

    private static ReadOnlySpan<byte> EnvelopeMagic => "AIMB"u8;

    private readonly VaultKeyManager _keyManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="AesGcmEncryptedBlobStore"/> class.
    /// </summary>
    /// <param name="keyManager">Vault key manager providing tenant-isolated AEAD keys and validated blob paths.</param>
    public AesGcmEncryptedBlobStore(VaultKeyManager keyManager)
    {
        ArgumentNullException.ThrowIfNull(keyManager);
        _keyManager = keyManager;
    }

    /// <inheritdoc />
    public Task<EncryptedBlobDescriptor> SaveEncryptedAsync(
        SaveEncryptedBlobRequest request,
        Stream plaintextStream,
        CancellationToken ct) =>
        SaveEncryptedCoreAsync(request, plaintextStream, explicitAccountKdfSalt: null, ct);

    /// <summary>
    /// Seals and persists an encrypted clinical upload bound to an explicit per-account 32-byte <paramref name="accountKdfSalt"/>.
    /// </summary>
    /// <param name="request">Blob encryption metadata.</param>
    /// <param name="plaintextStream">Plaintext document stream.</param>
    /// <param name="accountKdfSalt">Optional 32-byte per-account KDF salt (or empty for legacy fallback).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Descriptor of the sealed <c>AIMB</c> v1 envelope.</returns>
    public Task<EncryptedBlobDescriptor> SaveEncryptedAsync(
        SaveEncryptedBlobRequest request,
        Stream plaintextStream,
        ReadOnlyMemory<byte> accountKdfSalt,
        CancellationToken ct) =>
        SaveEncryptedCoreAsync(request, plaintextStream, explicitAccountKdfSalt: accountKdfSalt, ct);

    private async Task<EncryptedBlobDescriptor> SaveEncryptedCoreAsync(
        SaveEncryptedBlobRequest request,
        Stream plaintextStream,
        ReadOnlyMemory<byte>? explicitAccountKdfSalt,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plaintextStream);

        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(request.UserId, nameof(request));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(request.PatientId, nameof(request));
        string canonicalBlobId = VaultKeyManager.ValidateAndFormatUuidV7(request.BlobId, nameof(request));

        byte[] plaintextBytes = await ReadBoundedStreamAsync(plaintextStream, ct).ConfigureAwait(false);
        byte[] keyBytes = (explicitAccountKdfSalt.HasValue
            ? _keyManager.DeriveBlobEncryptionKey(request.UserId, explicitAccountKdfSalt.Value.Span)
            : _keyManager.DeriveBlobEncryptionKey(request.UserId)).ToArray();
        try
        {
            if (plaintextBytes.Length == 0)
            {
                throw new ArgumentException("Plaintext upload stream must contain at least 1 byte.", nameof(plaintextStream));
            }

            string computedSha256Hex = Convert.ToHexStringLower(SHA256.HashData(plaintextBytes));
            if (!string.IsNullOrWhiteSpace(request.ExpectedPlaintextSha256Hex))
            {
                string expectedNormalized = NormalizeAndValidateSha256Hex(request.ExpectedPlaintextSha256Hex, nameof(request));
                if (!FixedTimeHexEquals(computedSha256Hex, expectedNormalized))
                {
                    throw new CryptographicException("Plaintext stream SHA-256 digest did not match ExpectedPlaintextSha256Hex.");
                }
            }

            byte[] envelope = SealEnvelope(
                keyBytes,
                canonicalUserId,
                canonicalPatientId,
                canonicalBlobId,
                computedSha256Hex,
                plaintextBytes);

            string targetFilePath = _keyManager.GetEncryptedBlobFilePath(request.UserId, request.BlobId);
            await WriteOwnerOnlyFileAsync(targetFilePath, envelope, ct).ConfigureAwait(false);

            string relativePath = $"blobs/{canonicalBlobId}.enc";
            return new EncryptedBlobDescriptor(
                BlobId: request.BlobId,
                BlobRelativePath: relativePath,
                PlaintextSha256Hex: computedSha256Hex,
                PlaintextSizeBytes: plaintextBytes.Length,
                CiphertextEnvelopeSizeBytes: envelope.Length,
                EncryptedAtUtc: request.EncryptedAtUtc);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    /// <inheritdoc />
    public Task<Stream> OpenDecryptedReadAsync(
        Guid userId,
        Guid patientId,
        Guid blobId,
        string expectedPlaintextSha256Hex,
        CancellationToken ct) =>
        OpenDecryptedReadCoreAsync(userId, patientId, blobId, expectedPlaintextSha256Hex, explicitAccountKdfSalt: null, ct);

    /// <summary>
    /// Decrypts and verifies an <c>AIMB</c> v1 blob in memory using an explicit per-account <paramref name="accountKdfSalt"/>.
    /// </summary>
    /// <param name="userId">Verified owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Bound patient UUIDv7 identifier.</param>
    /// <param name="blobId">Target encrypted blob UUIDv7 identifier.</param>
    /// <param name="expectedPlaintextSha256Hex">Expected lowercase 64-char SHA-256 hex digest.</param>
    /// <param name="accountKdfSalt">Optional 32-byte per-account KDF salt (or empty for legacy fallback).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>In-memory read-only stream over authenticated plaintext bytes.</returns>
    public Task<Stream> OpenDecryptedReadAsync(
        Guid userId,
        Guid patientId,
        Guid blobId,
        string expectedPlaintextSha256Hex,
        ReadOnlyMemory<byte> accountKdfSalt,
        CancellationToken ct) =>
        OpenDecryptedReadCoreAsync(userId, patientId, blobId, expectedPlaintextSha256Hex, explicitAccountKdfSalt: accountKdfSalt, ct);

    private async Task<Stream> OpenDecryptedReadCoreAsync(
        Guid userId,
        Guid patientId,
        Guid blobId,
        string expectedPlaintextSha256Hex,
        ReadOnlyMemory<byte>? explicitAccountKdfSalt,
        CancellationToken ct)
    {
        string canonicalUserId = VaultKeyManager.ValidateAndFormatUuidV7(userId, nameof(userId));
        string canonicalPatientId = VaultKeyManager.ValidateAndFormatUuidV7(patientId, nameof(patientId));
        string canonicalBlobId = VaultKeyManager.ValidateAndFormatUuidV7(blobId, nameof(blobId));
        string normalizedSha256 = NormalizeAndValidateSha256Hex(expectedPlaintextSha256Hex, nameof(expectedPlaintextSha256Hex));

        string targetFilePath = _keyManager.GetEncryptedBlobFilePath(userId, blobId);
        if (!File.Exists(targetFilePath))
        {
            throw new FileNotFoundException("Encrypted clinical document blob was not found in the user vault.", targetFilePath);
        }

        byte[] envelope = await File.ReadAllBytesAsync(targetFilePath, ct).ConfigureAwait(false);
        byte[] keyBytes = (explicitAccountKdfSalt.HasValue
            ? _keyManager.DeriveBlobEncryptionKey(userId, explicitAccountKdfSalt.Value.Span)
            : _keyManager.DeriveBlobEncryptionKey(userId)).ToArray();
        try
        {
            byte[] plaintext = OpenEnvelope(
                keyBytes,
                canonicalUserId,
                canonicalPatientId,
                canonicalBlobId,
                normalizedSha256,
                envelope);

            string actualSha256 = Convert.ToHexStringLower(SHA256.HashData(plaintext));
            if (!FixedTimeHexEquals(actualSha256, normalizedSha256))
            {
                CryptographicOperations.ZeroMemory(plaintext);
                throw new CryptographicException("Decrypted blob plaintext failed SHA-256 verification.");
            }

            return new MemoryStream(plaintext, index: 0, count: plaintext.Length, writable: false, publiclyVisible: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    /// <inheritdoc />
    public Task<bool> DeleteBlobAsync(
        Guid userId,
        Guid blobId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string targetFilePath = _keyManager.GetEncryptedBlobFilePath(userId, blobId);
        if (!File.Exists(targetFilePath))
        {
            return Task.FromResult(false);
        }

        File.Delete(targetFilePath);
        return Task.FromResult(true);
    }

    /// <summary>
    /// Re-seals an existing quarantined blob in memory under a fresh 12-byte CSPRNG nonce when rerouted to a household dependant's <paramref name="targetPatientId"/>.
    /// </summary>
    /// <param name="userId">Verified owning account UUIDv7 identifier.</param>
    /// <param name="sourcePatientId">Original upload patient UUIDv7 bound in current AAD.</param>
    /// <param name="targetPatientId">Target household patient UUIDv7 to bind in new AAD.</param>
    /// <param name="blobId">Target encrypted blob UUIDv7 identifier.</param>
    /// <param name="expectedPlaintextSha256Hex">Lowercase 64-character SHA-256 hex digest of plaintext.</param>
    /// <param name="resealedAtUtc">UTC timestamp of the re-seal operation.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Updated <see cref="EncryptedBlobDescriptor"/> bound to <paramref name="targetPatientId"/>.</returns>
    public async Task<EncryptedBlobDescriptor> ResealForPatientAsync(
        Guid userId,
        Guid sourcePatientId,
        Guid targetPatientId,
        Guid blobId,
        string expectedPlaintextSha256Hex,
        DateTimeOffset resealedAtUtc,
        CancellationToken ct)
    {
        Stream decryptedStream = await OpenDecryptedReadAsync(
            userId,
            sourcePatientId,
            blobId,
            expectedPlaintextSha256Hex,
            ct).ConfigureAwait(false);

        await using (decryptedStream.ConfigureAwait(false))
        {
            SaveEncryptedBlobRequest saveRequest = new(
                UserId: userId,
                PatientId: targetPatientId,
                BlobId: blobId,
                ExpectedPlaintextSha256Hex: expectedPlaintextSha256Hex,
                EncryptedAtUtc: resealedAtUtc);

            return await SaveEncryptedAsync(saveRequest, decryptedStream, ct).ConfigureAwait(false);
        }
    }

    private static byte[] SealEnvelope(
        ReadOnlySpan<byte> keyBytes,
        string canonicalUserId,
        string canonicalPatientId,
        string canonicalBlobId,
        string sha256Hex,
        ReadOnlySpan<byte> plaintext)
    {
        byte[] envelope = new byte[HeaderSizeBytes + plaintext.Length];
        EnvelopeMagic.CopyTo(envelope.AsSpan(0, 4));
        envelope[4] = EnvelopeFormatVersion;

        Span<byte> nonce = envelope.AsSpan(5, NonceSizeBytes);
        Span<byte> tag = envelope.AsSpan(5 + NonceSizeBytes, TagSizeBytes);
        Span<byte> ciphertext = envelope.AsSpan(HeaderSizeBytes, plaintext.Length);

        RandomNumberGenerator.Fill(nonce);
        byte[] associatedData = BuildAssociatedData(canonicalUserId, canonicalPatientId, canonicalBlobId, sha256Hex);

        using AesGcm aesGcm = new(keyBytes, TagSizeBytes);
        aesGcm.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
        return envelope;
    }

    private static byte[] OpenEnvelope(
        ReadOnlySpan<byte> keyBytes,
        string canonicalUserId,
        string canonicalPatientId,
        string canonicalBlobId,
        string sha256Hex,
        ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length <= HeaderSizeBytes)
        {
            throw new CryptographicException("Encrypted blob envelope is truncated or empty.");
        }

        if (!envelope[..4].SequenceEqual(EnvelopeMagic) || envelope[4] != EnvelopeFormatVersion)
        {
            throw new CryptographicException("Encrypted blob envelope magic header or format version is invalid.");
        }

        ReadOnlySpan<byte> nonce = envelope.Slice(5, NonceSizeBytes);
        ReadOnlySpan<byte> tag = envelope.Slice(5 + NonceSizeBytes, TagSizeBytes);
        ReadOnlySpan<byte> ciphertext = envelope[HeaderSizeBytes..];

        byte[] associatedData = BuildAssociatedData(canonicalUserId, canonicalPatientId, canonicalBlobId, sha256Hex);
        byte[] plaintext = new byte[ciphertext.Length];
        try
        {
            using AesGcm aesGcm = new(keyBytes, TagSizeBytes);
            aesGcm.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    private static byte[] BuildAssociatedData(
        string canonicalUserId,
        string canonicalPatientId,
        string canonicalBlobId,
        string sha256Hex) =>
        Encoding.UTF8.GetBytes($"ai-medical:blob:v1:{canonicalUserId}:{canonicalPatientId}:{canonicalBlobId}:{sha256Hex}");

    private static async Task<byte[]> ReadBoundedStreamAsync(Stream input, CancellationToken ct)
    {
        using MemoryStream buffer = new();
        byte[] chunk = new byte[16 * 1024];
        try
        {
            long totalRead = 0;
            while (true)
            {
                int bytesRead = await input.ReadAsync(chunk, ct).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    break;
                }

                totalRead += bytesRead;
                if (totalRead > MaxPlaintextBlobBytes)
                {
                    throw new InvalidOperationException($"Plaintext upload exceeds maximum permitted size of {MaxPlaintextBlobBytes} bytes.");
                }

                await buffer.WriteAsync(chunk.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
            }

            return buffer.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chunk);
            if (buffer.TryGetBuffer(out ArraySegment<byte> internalSegment) && internalSegment.Array is not null)
            {
                CryptographicOperations.ZeroMemory(internalSegment.Array.AsSpan(internalSegment.Offset, internalSegment.Count));
            }
        }
    }

    private static async Task WriteOwnerOnlyFileAsync(string targetFilePath, byte[] envelope, CancellationToken ct)
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        FileStream fileStream = new(targetFilePath, options);
        await using (fileStream.ConfigureAwait(false))
        {
            await fileStream.WriteAsync(envelope, ct).ConfigureAwait(false);
            await fileStream.FlushAsync(ct).ConfigureAwait(false);
        }

        VaultKeyManager.EnforceRestrictiveFilePermissions(targetFilePath);
    }

    private static string NormalizeAndValidateSha256Hex(string sha256Hex, string paramName) =>
        Internal.SqliteValueCodec.NormalizeSha256HexLower(sha256Hex, paramName);

    private static bool FixedTimeHexEquals(string leftHex, string rightHex)
    {
        byte[] leftBytes = Encoding.ASCII.GetBytes(leftHex);
        byte[] rightBytes = Encoding.ASCII.GetBytes(rightHex);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }
}
