using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Identifies the provenance of an anthropometric or vital-sign measurement.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<AnthropometricSourceKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<AnthropometricSourceKind>))]
public enum AnthropometricSourceKind
{
    /// <summary>
    /// Reported conversationally by the user.
    /// </summary>
    [JsonStringEnumMemberName("user_reported")]
    UserReported = 0,

    /// <summary>
    /// Extracted from a verified clinical document.
    /// </summary>
    [JsonStringEnumMemberName("clinical_document")]
    ClinicalDocument = 1,
}
