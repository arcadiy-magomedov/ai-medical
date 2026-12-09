using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Single prescribed set row projected into <see cref="WorkoutExerciseTrackerItemDto"/>.
/// </summary>
/// <param name="SetOrder">1-based set index within the exercise.</param>
/// <param name="TargetRepsMin">Minimum prescribed repetitions.</param>
/// <param name="TargetRepsMax">Maximum prescribed repetitions.</param>
/// <param name="TargetLoadKgText">Exact decimal target load in kilograms, if external load is prescribed.</param>
/// <param name="TargetRpeText">Exact decimal target RPE, if specified.</param>
/// <param name="TargetRir">Target repetitions in reserve, if specified.</param>
public sealed record WorkoutSetTrackerItemDto(
    [property: JsonPropertyName("setOrder")] int SetOrder,
    [property: JsonPropertyName("targetRepsMin")] int TargetRepsMin,
    [property: JsonPropertyName("targetRepsMax")] int TargetRepsMax,
    [property: JsonPropertyName("targetLoadKgText")] string? TargetLoadKgText,
    [property: JsonPropertyName("targetRpeText")] string? TargetRpeText,
    [property: JsonPropertyName("targetRir")] int? TargetRir);
