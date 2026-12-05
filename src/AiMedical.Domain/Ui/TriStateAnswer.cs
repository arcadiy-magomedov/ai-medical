using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Tri-state boolean answer preserving <c>"unanswered"</c> so untouched fields never forge symptom denials (<c>SPEC-13</c> <c>F13</c>).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<TriStateAnswer>))]
[JsonConverter(typeof(JsonStringEnumConverter<TriStateAnswer>))]
public enum TriStateAnswer
{
    /// <summary>
    /// User did not answer this optional question.
    /// </summary>
    [JsonStringEnumMemberName("unanswered")]
    Unanswered = 0,

    /// <summary>
    /// Explicitly affirmed by the user.
    /// </summary>
    [JsonStringEnumMemberName("yes")]
    Yes = 1,

    /// <summary>
    /// Explicitly negated by the user.
    /// </summary>
    [JsonStringEnumMemberName("no")]
    No = 2,

    /// <summary>
    /// User indicated uncertainty.
    /// </summary>
    [JsonStringEnumMemberName("unsure")]
    Unsure = 3,
}
