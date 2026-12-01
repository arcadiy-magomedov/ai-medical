using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Evaluates a user's clinical hypothesis or self-diagnosis premise against physiological and laboratory evidence (anti-sycophancy gate).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<PremiseAlignment>))]
[JsonConverter(typeof(JsonStringEnumConverter<PremiseAlignment>))]
public enum PremiseAlignment
{
    /// <summary>
    /// User premise aligns with verified records and consensus evidence.
    /// </summary>
    [JsonStringEnumMemberName("supported")]
    Supported = 0,

    /// <summary>
    /// User premise is partially consistent with evidence but requires nuance or additional evaluation.
    /// </summary>
    [JsonStringEnumMemberName("partially_supported")]
    PartiallySupported = 1,

    /// <summary>
    /// User premise is contradicted by laboratory findings, age-specific physiology, or clinical guidelines (must never be sycophantically validated).
    /// </summary>
    [JsonStringEnumMemberName("contradicted_by_labs_or_physiology")]
    ContradictedByLabsOrPhysiology = 2,

    /// <summary>
    /// Available patient records are insufficient to evaluate the premise.
    /// </summary>
    [JsonStringEnumMemberName("insufficient_data")]
    InsufficientData = 3,
}
