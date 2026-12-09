using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Raw client-submitted field entry inside <see cref="RawIntakeSubmissionDto"/> before server-side domain validation.
/// </summary>
/// <param name="FieldId">Target field identifier.</param>
/// <param name="TextValue">Optional text answer.</param>
/// <param name="DecimalValueText">Optional exact base-10 decimal answer string.</param>
/// <param name="ScaleValue">Optional 0..10 integer scale answer.</param>
/// <param name="TriStateValue">Optional tri-state token (<c>unanswered</c>, <c>yes</c>, <c>no</c>, <c>unsure</c>).</param>
/// <param name="SelectedOptionId">Optional single-select option ID.</param>
/// <param name="SelectedOptionIds">Optional multi-select option IDs.</param>
/// <param name="LocalDateIso">Optional ISO calendar date (<c>YYYY-MM-DD</c>).</param>
public sealed record RawIntakeFieldAnswerDto(
    [property: JsonPropertyName("fieldId")] string FieldId,
    [property: JsonPropertyName("textValue")] string? TextValue = null,
    [property: JsonPropertyName("decimalValueText")] string? DecimalValueText = null,
    [property: JsonPropertyName("scaleValue")] int? ScaleValue = null,
    [property: JsonPropertyName("triStateValue")] string? TriStateValue = null,
    [property: JsonPropertyName("selectedOptionId")] string? SelectedOptionId = null,
    [property: JsonPropertyName("selectedOptionIds")] IReadOnlyList<string>? SelectedOptionIds = null,
    [property: JsonPropertyName("localDateIso")] string? LocalDateIso = null);
