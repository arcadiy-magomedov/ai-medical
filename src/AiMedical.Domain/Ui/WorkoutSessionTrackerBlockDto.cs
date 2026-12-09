using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Live workout companion block projected deterministically after <c>PersonalTrainerSafetyGate</c> approval (<c>SPEC-13</c> Section 4.2).
/// </summary>
/// <param name="BlockId">Deterministic block identifier.</param>
/// <param name="RoutineId">Bound <c>training_routines.routine_id</c>.</param>
/// <param name="DayNumber">1-based workout day index.</param>
/// <param name="DayTitleLocalized">Localized workout day title.</param>
/// <param name="IsPediatric">Whether pediatric youth athlete guardrails apply.</param>
/// <param name="AppliedSafetyNotes">Localized orthopedic/medical accommodations.</param>
/// <param name="Exercises">Prescribed exercises for the session.</param>
public sealed record WorkoutSessionTrackerBlockDto(
    [property: JsonPropertyName("blockId")] string BlockId,
    [property: JsonPropertyName("routineId")] Guid RoutineId,
    [property: JsonPropertyName("dayNumber")] int DayNumber,
    [property: JsonPropertyName("dayTitleLocalized")] string DayTitleLocalized,
    [property: JsonPropertyName("isPediatric")] bool IsPediatric,
    [property: JsonPropertyName("appliedSafetyNotes")] IReadOnlyList<string> AppliedSafetyNotes,
    [property: JsonPropertyName("exercises")] IReadOnlyList<WorkoutExerciseTrackerItemDto> Exercises);
