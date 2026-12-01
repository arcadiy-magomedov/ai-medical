using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Tracks LOINC normalization confidence for a stored laboratory observation.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<LoincMappingStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<LoincMappingStatus>))]
public enum LoincMappingStatus
{
    /// <summary>
    /// Deterministically mapped to a verified canonical LOINC code and specimen matrix.
    /// </summary>
    [JsonStringEnumMemberName("canonical")]
    Canonical = 0,

    /// <summary>
    /// Provisionally mapped pending disambiguation of assay or matrix specificity.
    /// </summary>
    [JsonStringEnumMemberName("provisional")]
    Provisional = 1,

    /// <summary>
    /// Retained with raw local analyte label when no safe LOINC mapping matched.
    /// </summary>
    [JsonStringEnumMemberName("unmapped_local")]
    UnmappedLocal = 2,
}
