using System.Text.Json.Serialization;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Client interaction delta for <c>workout_pain_flagged</c> (<c>SPEC-13</c> Section 4.2, <c>F12</c>).
/// </summary>
internal sealed record WorkoutPainFlagDeltaDto(
    [property: JsonPropertyName("exerciseCode")] string ExerciseCode,
    [property: JsonPropertyName("setOrder")] int SetOrder,
    [property: JsonPropertyName("painSeverity0To10")] int PainSeverity0To10,
    [property: JsonPropertyName("warningSymptoms")] IReadOnlyList<string>? WarningSymptoms = null,
    [property: JsonPropertyName("locationNote")] string? LocationNote = null);
