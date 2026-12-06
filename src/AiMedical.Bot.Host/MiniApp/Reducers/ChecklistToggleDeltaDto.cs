using System.Text.Json.Serialization;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Client checklist completion payload for <c>checklist_completed</c> (<c>SPEC-13</c> Section 4.2).
/// </summary>
internal sealed record ChecklistToggleDeltaDto(
    [property: JsonPropertyName("completedItemIds")] IReadOnlyList<string> CompletedItemIds);
