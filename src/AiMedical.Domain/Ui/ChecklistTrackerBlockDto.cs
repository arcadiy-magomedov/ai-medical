using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Regimen or entailment-approved action checklist block (<c>SPEC-13</c> Section 3).
/// </summary>
/// <param name="BlockId">Deterministic block identifier.</param>
/// <param name="TitleLocalized">Localized checklist heading.</param>
/// <param name="Items">Checklist items.</param>
public sealed record ChecklistTrackerBlockDto(
    [property: JsonPropertyName("blockId")] string BlockId,
    [property: JsonPropertyName("titleLocalized")] string TitleLocalized,
    [property: JsonPropertyName("items")] IReadOnlyList<ChecklistItemDto> Items);
