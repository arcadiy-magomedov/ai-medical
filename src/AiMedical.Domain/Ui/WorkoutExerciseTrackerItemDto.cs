using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Prescribed exercise card projected deterministically from a safety-approved <c>TrainingRoutineProposalDto</c>.
/// </summary>
/// <param name="ExerciseCode">Canonical snake_case exercise slug.</param>
/// <param name="DisplayName">Localized exercise display title.</param>
/// <param name="MovementPattern">Canonical movement pattern slug.</param>
/// <param name="IllustrationSvgId">Bundled local SVG asset identifier (<c>hinge</c>, <c>squat</c>, etc.).</param>
/// <param name="CoachingCueLocalized">Optional localized safety/coaching cue.</param>
/// <param name="RestSeconds">Prescribed inter-set rest countdown in seconds.</param>
/// <param name="Sets">Prescribed working sets.</param>
public sealed record WorkoutExerciseTrackerItemDto(
    [property: JsonPropertyName("exerciseCode")] string ExerciseCode,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("movementPattern")] string MovementPattern,
    [property: JsonPropertyName("illustrationSvgId")] string IllustrationSvgId,
    [property: JsonPropertyName("coachingCueLocalized")] string? CoachingCueLocalized,
    [property: JsonPropertyName("restSeconds")] int RestSeconds,
    [property: JsonPropertyName("sets")] IReadOnlyList<WorkoutSetTrackerItemDto> Sets);
