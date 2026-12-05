using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Validated, canonicalized answer item persisted inside <see cref="ValidatedIntakePayloadDto"/> (<c>SPEC-13</c> Sections 4.1 &amp; 5.3).
/// </summary>
/// <param name="FieldId">Verified field identifier.</param>
/// <param name="TemplateId">Verified catalog template ID.</param>
/// <param name="Kind">Verified field kind.</param>
/// <param name="TextValue">Validated text value.</param>
/// <param name="DecimalValueText">Validated exact base-10 decimal string.</param>
/// <param name="CanonicalUcumUnit">Validated canonical UCUM unit.</param>
/// <param name="ScaleValue">Validated 0..10 integer scale value.</param>
/// <param name="TriStateValue">Validated <see cref="TriStateAnswer"/> preserving <c>unanswered</c>.</param>
/// <param name="SelectedOptionId">Validated single-select option ID.</param>
/// <param name="SelectedOptionIds">Validated multi-select option IDs.</param>
/// <param name="LocalDateIso">Validated ISO calendar date (<c>YYYY-MM-DD</c>).</param>
public sealed record ValidatedIntakeAnswerItemDto(
    [property: JsonPropertyName("fieldId")] string FieldId,
    [property: JsonPropertyName("templateId")] string TemplateId,
    [property: JsonPropertyName("kind")] IntakeFieldKind Kind,
    [property: JsonPropertyName("textValue")] string? TextValue = null,
    [property: JsonPropertyName("decimalValueText")] string? DecimalValueText = null,
    [property: JsonPropertyName("canonicalUcumUnit")] string? CanonicalUcumUnit = null,
    [property: JsonPropertyName("scaleValue")] int? ScaleValue = null,
    [property: JsonPropertyName("triStateValue")] TriStateAnswer? TriStateValue = null,
    [property: JsonPropertyName("selectedOptionId")] string? SelectedOptionId = null,
    [property: JsonPropertyName("selectedOptionIds")] IReadOnlyList<string>? SelectedOptionIds = null,
    [property: JsonPropertyName("localDateIso")] string? LocalDateIso = null);
