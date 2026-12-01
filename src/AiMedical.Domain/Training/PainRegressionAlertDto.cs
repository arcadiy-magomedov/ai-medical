namespace AiMedical.Domain.Training;

/// <summary>
/// Deterministic pain-flag regression alert surfaced inside <see cref="TrainingDiaryAnalysisDto"/>.
/// </summary>
/// <param name="ExerciseCode">Canonical exercise slug where pain was logged.</param>
/// <param name="MovementPattern">Associated movement pattern.</param>
/// <param name="PainLocation">Reported anatomical site.</param>
/// <param name="MaxPainSeverity">Peak reported pain severity (<c>1..10</c>).</param>
/// <param name="LastPainFreeLoadKg">Most recent pain-free external load in kilograms (<see cref="decimal"/>).</param>
/// <param name="PainTriggerLoadKg">External load at which pain was triggered (<see cref="decimal"/>).</param>
/// <param name="AlertCode">Machine-readable alert code (for example, <c>PAIN_FLAG_ACTIVE_EXERCISE_BLOCK</c> or <c>RECURRENT_MOVEMENT_PATTERN_PAIN_ALERT</c>).</param>
public sealed record PainRegressionAlertDto(
    string ExerciseCode,
    MovementPattern MovementPattern,
    string? PainLocation,
    int? MaxPainSeverity,
    decimal? LastPainFreeLoadKg,
    decimal? PainTriggerLoadKg,
    string AlertCode);
