using System.Text.Json.Serialization;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Batch workout submission payload returned by <c>Telegram.WebApp.sendData()</c> for <c>workout_session_completed</c> or <c>workout_progress_saved</c> (<c>SPEC-13</c>).
/// </summary>
internal sealed record WorkoutBatchSubmissionDeltaDto(
    [property: JsonPropertyName("sets")] IReadOnlyList<WorkoutSetEventDeltaDto> Sets,
    [property: JsonPropertyName("durationMinutes")] int? DurationMinutes = null,
    [property: JsonPropertyName("sessionRpe")] int? SessionRpe = null);
