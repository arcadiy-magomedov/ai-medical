using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Closed catalog-backed field specification inside <see cref="FormGroupBlockDto"/> (<c>SPEC-13</c> Section 4.1).
/// </summary>
/// <param name="FieldId">Unique field key within the form.</param>
/// <param name="TemplateId">Originating <see cref="IntakeQuestionCatalog"/> template ID.</param>
/// <param name="Kind">Field input kind.</param>
/// <param name="LabelLocalized">Localized field label.</param>
/// <param name="Required">Whether a non-empty answer is required.</param>
/// <param name="MaxLength">Optional character ceiling for text fields.</param>
/// <param name="CanonicalUcumUnit">Optional canonical UCUM unit for decimal fields.</param>
/// <param name="MinDecimalText">Optional minimum exact base-10 decimal bound.</param>
/// <param name="MaxDecimalText">Optional maximum exact base-10 decimal bound.</param>
/// <param name="StepDecimalText">Optional step increment string.</param>
/// <param name="MinLabelLocalized">Optional 0-anchor label for 0..10 scales.</param>
/// <param name="MaxLabelLocalized">Optional 10-anchor label for 0..10 scales.</param>
/// <param name="YesLabelLocalized">Optional localized Yes chip label.</param>
/// <param name="NoLabelLocalized">Optional localized No chip label.</param>
/// <param name="UnsureLabelLocalized">Optional localized Not-sure chip label.</param>
/// <param name="MinDateIso">Optional minimum ISO calendar date (<c>YYYY-MM-DD</c>).</param>
/// <param name="MaxDateIso">Optional maximum ISO calendar date (<c>YYYY-MM-DD</c>).</param>
/// <param name="Options">Optional closed catalog options.</param>
public sealed record IntakeFieldSpecDto(
    [property: JsonPropertyName("fieldId")] string FieldId,
    [property: JsonPropertyName("templateId")] string TemplateId,
    [property: JsonPropertyName("kind")] IntakeFieldKind Kind,
    [property: JsonPropertyName("labelLocalized")] string LabelLocalized,
    [property: JsonPropertyName("required")] bool Required = false,
    [property: JsonPropertyName("maxLength")] int? MaxLength = null,
    [property: JsonPropertyName("canonicalUcumUnit")] string? CanonicalUcumUnit = null,
    [property: JsonPropertyName("minDecimalText")] string? MinDecimalText = null,
    [property: JsonPropertyName("maxDecimalText")] string? MaxDecimalText = null,
    [property: JsonPropertyName("stepDecimalText")] string? StepDecimalText = null,
    [property: JsonPropertyName("minLabelLocalized")] string? MinLabelLocalized = null,
    [property: JsonPropertyName("maxLabelLocalized")] string? MaxLabelLocalized = null,
    [property: JsonPropertyName("yesLabelLocalized")] string? YesLabelLocalized = null,
    [property: JsonPropertyName("noLabelLocalized")] string? NoLabelLocalized = null,
    [property: JsonPropertyName("unsureLabelLocalized")] string? UnsureLabelLocalized = null,
    [property: JsonPropertyName("minDateIso")] string? MinDateIso = null,
    [property: JsonPropertyName("maxDateIso")] string? MaxDateIso = null,
    [property: JsonPropertyName("options")] IReadOnlyList<IntakeOptionChipDto>? Options = null);
