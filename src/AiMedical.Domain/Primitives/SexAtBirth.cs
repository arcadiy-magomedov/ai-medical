using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Represents biological sex recorded at birth for reference-interval and physiological equation stratification.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SexAtBirth>))]
[JsonConverter(typeof(JsonStringEnumConverter<SexAtBirth>))]
public enum SexAtBirth
{
    /// <summary>
    /// Female sex at birth.
    /// </summary>
    [JsonStringEnumMemberName("female")]
    Female = 0,

    /// <summary>
    /// Male sex at birth.
    /// </summary>
    [JsonStringEnumMemberName("male")]
    Male = 1,

    /// <summary>
    /// Intersex sex at birth (evaluates conservative union bounds on sex-dimorphic analytes with explicit ambiguity note).
    /// </summary>
    [JsonStringEnumMemberName("intersex")]
    Intersex = 2,
}
