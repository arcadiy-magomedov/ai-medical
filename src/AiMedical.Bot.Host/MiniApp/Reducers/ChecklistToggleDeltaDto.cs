using System.Text.Json.Serialization;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Client interaction delta for <c>checklist_toggled</c> (<c>SPEC-13</c> Section 4.2).
/// </summary>
internal sealed record ChecklistToggleDeltaDto(
    [property: JsonPropertyName("itemId")] string ItemId,
    [property: JsonPropertyName("completed")] bool Completed);
