using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Distinguishes pediatric (<c>&lt; 18</c> years) from adult (<c>&gt;= 18</c> years) clinical evaluation mode.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ClinicalMode>))]
[JsonConverter(typeof(JsonStringEnumConverter<ClinicalMode>))]
public enum ClinicalMode
{
    /// <summary>
    /// Pediatric evaluation mode (<c>Years &lt; 18</c>).
    /// </summary>
    [JsonStringEnumMemberName("pediatric")]
    Pediatric = 0,

    /// <summary>
    /// Adult evaluation mode (<c>Years &gt;= 18</c>).
    /// </summary>
    [JsonStringEnumMemberName("adult")]
    Adult = 1,
}
