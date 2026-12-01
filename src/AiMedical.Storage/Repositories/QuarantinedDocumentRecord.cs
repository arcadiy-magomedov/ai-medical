namespace AiMedical.Storage.Repositories;

/// <summary>
/// Represents a quarantined upload row stored in <c>medical.db.document_intake_staging</c> pending user identity resolution.
/// </summary>
/// <param name="StagingId">Canonical UUIDv7 staging identifier.</param>
/// <param name="UploadedInPatientId">Patient UUIDv7 of the Topic where the upload arrived.</param>
/// <param name="SuggestedPatientId">Optional matched household patient UUIDv7.</param>
/// <param name="BlobId">Encrypted blob UUIDv7.</param>
/// <param name="BlobRelativePath">Relative vault path (<c>blobs/{blobId}.enc</c>).</param>
/// <param name="BlobSha256Hex">Lowercase 64-character SHA-256 hex digest of plaintext.</param>
/// <param name="BlobSizeBytes">Encrypted or plaintext byte length.</param>
/// <param name="OriginalFilename">Original uploaded filename.</param>
/// <param name="DetectedLanguageTag">Detected BCP-47 language tag.</param>
/// <param name="ExtractedHeaderName">Optional extracted header name.</param>
/// <param name="ExtractedHeaderDob">Optional extracted header DateOfBirth.</param>
/// <param name="MismatchReasonCode">Canonical mismatch branch code.</param>
/// <param name="StagedExtractionJson">Serialized JSON object containing extracted candidate observations.</param>
/// <param name="ResolutionState">Current quarantine resolution state.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="ExpiresAtUtc">UTC TTL expiration timestamp.</param>
/// <param name="ResolvedAtUtc">Optional UTC resolution timestamp.</param>
public sealed record QuarantinedDocumentRecord(
    Guid StagingId,
    Guid UploadedInPatientId,
    Guid? SuggestedPatientId,
    Guid BlobId,
    string BlobRelativePath,
    string BlobSha256Hex,
    long BlobSizeBytes,
    string OriginalFilename,
    string DetectedLanguageTag,
    string? ExtractedHeaderName,
    DateOnly? ExtractedHeaderDob,
    string MismatchReasonCode,
    string StagedExtractionJson,
    string ResolutionState,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? ResolvedAtUtc);
