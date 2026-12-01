using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents the deterministic abnormality classification of a laboratory observation.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<LabAbnormalityClassification>))]
[JsonConverter(typeof(JsonStringEnumConverter<LabAbnormalityClassification>))]
public enum LabAbnormalityClassification
{
    /// <summary>
    /// Within the effective reference interval (<c>N</c>).
    /// </summary>
    [JsonStringEnumMemberName("N")]
    Normal = 0,

    /// <summary>
    /// Below the lower reference limit (<c>L</c>).
    /// </summary>
    [JsonStringEnumMemberName("L")]
    Low = 1,

    /// <summary>
    /// Critically below the lower panic threshold (<c>LL</c>).
    /// </summary>
    [JsonStringEnumMemberName("LL")]
    CriticalPanicLow = 2,

    /// <summary>
    /// Above the upper reference limit (<c>H</c>).
    /// </summary>
    [JsonStringEnumMemberName("H")]
    High = 3,

    /// <summary>
    /// Critically above the upper panic threshold (<c>HH</c>).
    /// </summary>
    [JsonStringEnumMemberName("HH")]
    CriticalPanicHigh = 4,

    /// <summary>
    /// Abnormal non-numeric/qualitative finding (<c>A</c>).
    /// </summary>
    [JsonStringEnumMemberName("A")]
    AbnormalQualitative = 5,

    /// <summary>
    /// Indeterminate due to censored inequality or unbounded qualitative result (<c>INDETERMINATE</c>).
    /// </summary>
    [JsonStringEnumMemberName("INDETERMINATE")]
    Indeterminate = 6,
}
