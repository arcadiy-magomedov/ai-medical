using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Distinguishes standing stature from recumbent length for WHO/CDC pediatric growth standards.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<HeightMeasurementMethod>))]
[JsonConverter(typeof(JsonStringEnumConverter<HeightMeasurementMethod>))]
public enum HeightMeasurementMethod
{
    /// <summary>
    /// Standing stature measurement (standard for ages <c>&gt;= 24</c> months).
    /// </summary>
    [JsonStringEnumMemberName("standing_stature")]
    StandingStature = 0,

    /// <summary>
    /// Recumbent crown-heel length measurement (standard for infants <c>&lt; 24</c> months).
    /// </summary>
    [JsonStringEnumMemberName("recumbent_length")]
    RecumbentLength = 1,
}
