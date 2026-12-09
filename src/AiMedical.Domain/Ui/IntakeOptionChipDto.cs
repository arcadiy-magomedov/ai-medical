using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Localized option chip within a <c>single_select</c> or <c>multi_select</c> catalog question.
/// </summary>
/// <param name="OptionId">Closed catalog option identifier.</param>
/// <param name="LabelLocalized">Server-localized option text.</param>
public sealed record IntakeOptionChipDto(
    [property: JsonPropertyName("optionId")] string OptionId,
    [property: JsonPropertyName("labelLocalized")] string LabelLocalized);
