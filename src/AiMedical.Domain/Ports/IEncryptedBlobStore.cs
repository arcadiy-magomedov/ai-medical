namespace AiMedical.Domain.Ports;

/// <summary>
/// Per-user AES-256-GCM encrypted clinical document blob store port (ADR-002 &amp; ADR-007).
/// Plaintext bytes are never persisted to disk and this port is never injected into Personal Trainer scopes.
/// </summary>
public interface IEncryptedBlobStore
{
    /// <summary>
    /// Encrypts <paramref name="plaintextStream"/> with per-user <c>AES-256-GCM</c> and writes only <c>blobs/{blob_id}.enc</c> to the user's vault.
    /// </summary>
    /// <param name="request">Tenant, patient, and blob identity binding parameters.</param>
    /// <param name="plaintextStream">In-memory or network stream containing raw document bytes.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="EncryptedBlobDescriptor"/>.</returns>
    Task<EncryptedBlobDescriptor> SaveEncryptedAsync(
        SaveEncryptedBlobRequest request,
        Stream plaintextStream,
        CancellationToken ct);

    /// <summary>
    /// Verifies AEAD authentication tag and associated data for <c>blobs/{blob_id}.enc</c> and returns an in-memory decrypted read stream.
    /// </summary>
    /// <param name="userId">Verified owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Bound patient UUIDv7 identifier verified in AEAD associated data.</param>
    /// <param name="blobId">Target encrypted blob UUIDv7 identifier.</param>
    /// <param name="expectedPlaintextSha256Hex">Lowercase 64-character SHA-256 hex digest bound in AEAD associated data.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A readable stream over verified plaintext bytes in memory.</returns>
    Task<Stream> OpenDecryptedReadAsync(
        Guid userId,
        Guid patientId,
        Guid blobId,
        string expectedPlaintextSha256Hex,
        CancellationToken ct);

    /// <summary>
    /// Unlinks <c>blobs/{blob_id}.enc</c> from the user's vault (for example, on quarantined upload discard, deduplication, or <c>/delete_document</c>).
    /// </summary>
    /// <param name="userId">Verified owning account UUIDv7 identifier.</param>
    /// <param name="blobId">Target encrypted blob UUIDv7 identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if the encrypted blob existed and was deleted; otherwise, <see langword="false"/>.</returns>
    Task<bool> DeleteBlobAsync(
        Guid userId,
        Guid blobId,
        CancellationToken ct);
}
