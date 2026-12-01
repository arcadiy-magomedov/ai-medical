namespace AiMedical.Domain.Training;

/// <summary>
/// Normalized input contract for a single performed workout set within <see cref="LogWorkoutSessionRequestDto"/> (all fractional metrics use <see cref="decimal"/>).
/// </summary>
/// <param name="SetOrder">1-based set sequence number within the workout session (<c>&gt;= 1</c>).</param>
/// <param name="ExerciseCode">Canonical <c>snake_case</c> exercise slug (for example, <c>romanian_deadlift</c>).</param>
/// <param name="ExerciseDisplayName">Localized or user-facing exercise display name.</param>
/// <param name="MovementPattern">Canonical movement pattern (<see cref="Training.MovementPattern"/>, for example, <see cref="MovementPattern.Hinge"/>).</param>
/// <param name="IsUnilateral">Indicates whether the set was performed unilaterally per limb.</param>
/// <param name="Reps">Completed repetitions (<c>0..1000</c>).</param>
/// <param name="LoadKg">External load in kilograms (<c>0.0m..1000.0m</c>), or <see langword="null"/> for unweighted bodyweight/timed sets.</param>
/// <param name="DurationSeconds">Optional duration in seconds (<c>1..86400</c>) for isometric holds or cardio intervals.</param>
/// <param name="DistanceMeters">Optional distance in meters (<c>&gt; 0m..250000m</c>).</param>
/// <param name="Rir">Optional repetitions in reserve (<c>0..10</c>).</param>
/// <param name="Rpe">Optional Borg CR10 / RIR-based rating of perceived exertion (<c>1.0m..10.0m</c>).</param>
/// <param name="PainFlag">Indicates whether pain or joint discomfort occurred on this set.</param>
/// <param name="PainLocation">Optional anatomical pain site (for example, <c>anterior_right_shoulder</c> or <c>lumbar_spine</c>).</param>
/// <param name="PainSeverity">Optional pain severity score (<c>1..10</c>) when <paramref name="PainFlag"/> is <see langword="true"/>.</param>
/// <param name="PainNotes">Optional qualitative description of the pain trigger or character.</param>
public sealed record LoggedWorkoutSetInputDto(
    int SetOrder,
    string ExerciseCode,
    string ExerciseDisplayName,
    MovementPattern MovementPattern,
    bool IsUnilateral,
    int Reps,
    decimal? LoadKg,
    int? DurationSeconds,
    decimal? DistanceMeters,
    int? Rir,
    decimal? Rpe,
    bool PainFlag = false,
    string? PainLocation = null,
    int? PainSeverity = null,
    string? PainNotes = null);
