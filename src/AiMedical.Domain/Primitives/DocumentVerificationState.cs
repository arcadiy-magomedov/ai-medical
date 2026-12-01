using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Tracks the identity-verification lifecycle state of an uploaded clinical document.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<DocumentVerificationState>))]
[JsonConverter(typeof(JsonStringEnumConverter<DocumentVerificationState>))]
public enum DocumentVerificationState
{
    /// <summary>
    /// Encrypted in <c>blobs/{blob_id}.enc</c> and staged in <c>document_intake_staging</c> pending identity verification or user routing.
    /// </summary>
    [JsonStringEnumMemberName("quarantine")]
    Quarantine = 0,

    /// <summary>
    /// Verified as belonging to the target patient and committed to <c>clinical_documents</c>.
    /// </summary>
    [JsonStringEnumMemberName("verified")]
    Verified = 1,

    /// <summary>
    /// Rejected or discarded due to identity mismatch, expiration, or user cancellation.
    /// </summary>
    [JsonStringEnumMemberName("rejected")]
    Rejected = 2,
}
