using System.Text.Json.Serialization;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Client interaction delta for <c>workout_set_updated</c> (<c>SPEC-13</c> Section 4.2).
/// </summary>
internal sealed record WorkoutSetEventDeltaDto(
    [property: JsonPropertyName("exerciseCode")] string ExerciseCode,
    [property: JsonPropertyName("setOrder")] int SetOrder,
    [property: JsonPropertyName("completed")] bool Completed,
    [property: JsonPropertyName("actualReps")] int ActualReps,
    [property: JsonPropertyName("actualLoadKgText")] string? ActualLoadKgText = null,
    [property: JsonPropertyName("actualRpeText")] string? ActualRpeText = null);
