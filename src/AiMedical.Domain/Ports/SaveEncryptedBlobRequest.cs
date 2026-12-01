namespace AiMedical.Domain.Ports;

/// <summary>
/// Parameters binding an uploaded clinical document stream to per-user AES-256-GCM authenticated encryption (<c>{DataRoot}/users/{user_id}/blobs/{blob_id}.enc</c>).
/// </summary>
/// <param name="UserId">Verified owning account UUIDv7 identifier (derives <c>K_blob(UserId)</c> via HKDF-SHA256).</param>
/// <param name="PatientId">Target patient UUIDv7 identifier bound into AEAD associated data.</param>
/// <param name="BlobId">Canonical UUIDv7 blob identifier.</param>
/// <param name="ExpectedPlaintextSha256Hex">Optional precomputed 64-character lowercase SHA-256 hex digest of the plaintext stream.</param>
/// <param name="EncryptedAtUtc">UTC encryption timestamp supplied by <see cref="TimeProvider"/>.</param>
public sealed record SaveEncryptedBlobRequest(
    Guid UserId,
    Guid PatientId,
    Guid BlobId,
    string? ExpectedPlaintextSha256Hex,
    DateTimeOffset EncryptedAtUtc);
