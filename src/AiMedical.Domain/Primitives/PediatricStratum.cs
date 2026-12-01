using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Classifies chronological age into clinical pediatric and adult strata.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<PediatricStratum>))]
[JsonConverter(typeof(JsonStringEnumConverter<PediatricStratum>))]
public enum PediatricStratum
{
    /// <summary>
    /// Neonatal period from birth through 28 completed days of life (<c>TotalDays &lt;= 28</c>).
    /// </summary>
    [JsonStringEnumMemberName("neonate")]
    Neonate = 0,

    /// <summary>
    /// Infancy from 29 days of life up to 1 year (<c>TotalDays &gt; 28</c> and <c>Years &lt; 1</c>).
    /// </summary>
    [JsonStringEnumMemberName("infant")]
    Infant = 1,

    /// <summary>
    /// Childhood from 1 through 11 completed years (<c>1 &lt;= Years &lt; 12</c>).
    /// </summary>
    [JsonStringEnumMemberName("child")]
    Child = 2,

    /// <summary>
    /// Adolescence from 12 through 17 completed years (<c>12 &lt;= Years &lt; 18</c>).
    /// </summary>
    [JsonStringEnumMemberName("adolescent")]
    Adolescent = 3,

    /// <summary>
    /// Adulthood at 18 completed years or older (<c>Years &gt;= 18</c>).
    /// </summary>
    [JsonStringEnumMemberName("adult")]
    Adult = 4,
}
