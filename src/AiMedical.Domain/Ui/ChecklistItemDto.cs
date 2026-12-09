using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Single checkable item inside <see cref="ChecklistTrackerBlockDto"/>.
/// </summary>
/// <param name="ItemId">Deterministic item identifier.</param>
/// <param name="LabelLocalized">Localized item text.</param>
/// <param name="SubtitleLocalized">Optional schedule or context subtitle.</param>
/// <param name="Completed">Initial completion flag.</param>
public sealed record ChecklistItemDto(
    [property: JsonPropertyName("itemId")] string ItemId,
    [property: JsonPropertyName("labelLocalized")] string LabelLocalized,
    [property: JsonPropertyName("subtitleLocalized")] string? SubtitleLocalized,
    [property: JsonPropertyName("completed")] bool Completed);
