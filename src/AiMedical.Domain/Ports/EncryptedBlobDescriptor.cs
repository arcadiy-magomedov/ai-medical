namespace AiMedical.Domain.Ports;

/// <summary>
/// Metadata returned after sealing plaintext bytes into <c>{DataRoot}/users/{user_id}/blobs/{blob_id}.enc</c> without unencrypted disk writes.
/// </summary>
/// <param name="BlobId">Canonical UUIDv7 blob identifier.</param>
/// <param name="BlobRelativePath">Vault-relative encrypted path (<c>blobs/{blob_id}.enc</c>).</param>
/// <param name="PlaintextSha256Hex">Lowercase 64-character SHA-256 hex digest of the plaintext bytes.</param>
/// <param name="PlaintextSizeBytes">Plaintext byte count (<c>&gt; 0</c>).</param>
/// <param name="CiphertextEnvelopeSizeBytes">Total persisted <c>AIMB</c> AEAD envelope byte count on disk.</param>
/// <param name="EncryptedAtUtc">UTC timestamp when encryption completed.</param>
public sealed record EncryptedBlobDescriptor(
    Guid BlobId,
    string BlobRelativePath,
    string PlaintextSha256Hex,
    long PlaintextSizeBytes,
    long CiphertextEnvelopeSizeBytes,
    DateTimeOffset EncryptedAtUtc);
