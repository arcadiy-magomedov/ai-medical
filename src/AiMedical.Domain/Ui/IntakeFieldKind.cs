using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Closed field input types permitted inside <see cref="FormGroupBlockDto"/> (<c>SPEC-13</c> Section 4.1).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<IntakeFieldKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<IntakeFieldKind>))]
public enum IntakeFieldKind
{
    /// <summary>
    /// Single-line text field (<c>maxLength &lt;= 200</c>).
    /// </summary>
    [JsonStringEnumMemberName("short_text")]
    ShortText = 0,

    /// <summary>
    /// Multi-line text field (<c>maxLength &lt;= 800</c>).
    /// </summary>
    [JsonStringEnumMemberName("long_text")]
    LongText = 1,

    /// <summary>
    /// Exact base-10 <see cref="decimal"/> measurement bound to a closed UCUM unit.
    /// </summary>
    [JsonStringEnumMemberName("decimal_quantity")]
    DecimalQuantity = 2,

    /// <summary>
    /// Integer <c>0..10</c> symptom severity scale (unanswered until touched).
    /// </summary>
    [JsonStringEnumMemberName("scale_0_10")]
    ScaleZeroToTen = 3,

    /// <summary>
    /// Tri-state symptom toggle defaulting strictly to <see cref="TriStateAnswer.Unanswered"/> (<c>F13</c>).
    /// </summary>
    [JsonStringEnumMemberName("tri_state_boolean")]
    TriStateBoolean = 4,

    /// <summary>
    /// Single-choice catalog option chip selector.
    /// </summary>
    [JsonStringEnumMemberName("single_select")]
    SingleSelect = 5,

    /// <summary>
    /// Multi-choice catalog option chip selector (<c>maxItems &lt;= 12</c>).
    /// </summary>
    [JsonStringEnumMemberName("multi_select")]
    MultiSelect = 6,

    /// <summary>
    /// Calendar date (<c>YYYY-MM-DD</c>, validated <c>&lt;= today + 1d</c>).
    /// </summary>
    [JsonStringEnumMemberName("local_date")]
    LocalDate = 7,
}
