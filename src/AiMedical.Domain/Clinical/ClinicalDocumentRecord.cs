using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents an encrypted clinical document record tracked in <c>medical.db</c> and backed by <c>blobs/{blob_id}.enc</c>.
/// </summary>
/// <param name="DocumentId">Canonical UUIDv7 document or staging identifier.</param>
/// <param name="PatientId">Bound patient UUIDv7 identifier.</param>
/// <param name="BlobId">Canonical UUIDv7 encrypted blob identifier.</param>
/// <param name="BlobSha256Hex">Lowercase 64-character SHA-256 hex digest of the plaintext upload bytes.</param>
/// <param name="BlobRelativePath">Relative vault path (<c>blobs/{blob_id}.enc</c>).</param>
/// <param name="BlobSizeBytes">Encrypted or plaintext byte length (<c>&gt; 0</c>).</param>
/// <param name="MimeType">Verified MIME type (for example, <c>application/pdf</c> or <c>image/png</c>).</param>
/// <param name="OriginalFilename">Original upload filename (never sent to external LLM prompts).</param>
/// <param name="DocumentKind">Clinical document category.</param>
/// <param name="VerificationState">Identity verification lifecycle state (<c>Quarantine</c>, <c>Verified</c>, or <c>Rejected</c>).</param>
/// <param name="LanguageTag">Detected document BCP-47 language tag (for example, <c>cs-CZ</c>, <c>ru-RU</c>, <c>en-US</c>).</param>
/// <param name="SourceFacilityName">Optional laboratory or clinic name.</param>
/// <param name="SpecimenOrExamAtUtc">Optional specimen collection or examination UTC timestamp.</param>
/// <param name="ReportedAtUtc">Optional report sign-off UTC timestamp.</param>
/// <param name="ExtractionModelId">Identifier of the parser/model that extracted structured fields.</param>
/// <param name="ExtractionConfidence">Extraction confidence score in <c>[0.0m, 1.0m]</c>.</param>
/// <param name="IdentityMatchMode">Verification match mode once committed.</param>
/// <param name="ExtractedHeaderName">Extracted patient header name (used locally for identity check).</param>
/// <param name="ExtractedHeaderDob">Extracted patient header date of birth (national IDs are never persisted).</param>
/// <param name="IngestedAtUtc">UTC ingestion timestamp.</param>
/// <param name="ExtractedRedactedText">Optional national-ID-redacted full text extracted from the document for clinical specialist review (ADR-012).</param>
public sealed record ClinicalDocumentRecord(
    Guid DocumentId,
    Guid PatientId,
    Guid BlobId,
    string BlobSha256Hex,
    string BlobRelativePath,
    long BlobSizeBytes,
    string MimeType,
    string OriginalFilename,
    ClinicalDocumentKind DocumentKind,
    DocumentVerificationState VerificationState,
    string LanguageTag,
    string? SourceFacilityName,
    DateTimeOffset? SpecimenOrExamAtUtc,
    DateTimeOffset? ReportedAtUtc,
    string ExtractionModelId,
    decimal ExtractionConfidence,
    DocumentIdentityMatchMode? IdentityMatchMode,
    string? ExtractedHeaderName,
    DateOnly? ExtractedHeaderDob,
    DateTimeOffset IngestedAtUtc,
    string? ExtractedRedactedText = null);
