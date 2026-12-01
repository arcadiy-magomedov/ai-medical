using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Identifies the provenance of the reference interval applied to a laboratory observation.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ReferenceRangeSource>))]
[JsonConverter(typeof(JsonStringEnumConverter<ReferenceRangeSource>))]
public enum ReferenceRangeSource
{
    /// <summary>
    /// Instrument-specific interval printed directly on the laboratory report.
    /// </summary>
    [JsonStringEnumMemberName("lab_printed")]
    LabPrinted = 0,

    /// <summary>
    /// Age- and sex-stratified pediatric fallback catalog (CALIPER-aligned).
    /// </summary>
    [JsonStringEnumMemberName("pediatric_age_sex_fallback")]
    PediatricAgeSexFallback = 1,

    /// <summary>
    /// Sex-stratified adult fallback catalog (<c>&gt;= 18</c> years).
    /// </summary>
    [JsonStringEnumMemberName("adult_sex_fallback")]
    AdultSexFallback = 2,

    /// <summary>
    /// Qualitative or unbounded analyte without numeric reference bounds.
    /// </summary>
    [JsonStringEnumMemberName("qualitative_or_unbounded")]
    QualitativeOrUnbounded = 3,
}
