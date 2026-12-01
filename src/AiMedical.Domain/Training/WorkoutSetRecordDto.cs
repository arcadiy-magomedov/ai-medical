namespace AiMedical.Domain.Training;

/// <summary>
/// Persisted workout set snapshot carrying deterministic <see cref="decimal"/> tonnage and estimated 1RM metrics.
/// </summary>
/// <param name="WorkoutSetId">Canonical UUIDv7 set identifier.</param>
/// <param name="SetOrder">1-based set sequence number within the session.</param>
/// <param name="ExerciseCode">Canonical <c>snake_case</c> exercise slug.</param>
/// <param name="ExerciseDisplayName">Localized display name.</param>
/// <param name="MovementPattern">Canonical movement pattern.</param>
/// <param name="IsUnilateral">Indicates unilateral execution.</param>
/// <param name="Reps">Completed repetitions.</param>
/// <param name="LoadKg">External load in kilograms (<see cref="decimal"/>).</param>
/// <param name="DurationSeconds">Optional duration in seconds.</param>
/// <param name="DistanceMeters">Optional distance in meters (<see cref="decimal"/>).</param>
/// <param name="Rir">Optional repetitions in reserve (<c>0..10</c>).</param>
/// <param name="Rpe">Optional perceived exertion (<c>1.0m..10.0m</c>).</param>
/// <param name="TonnageKg">Deterministic set tonnage (<c>Reps * LoadKg</c>) in kilograms.</param>
/// <param name="EstimatedOneRepMaxKg">Deterministic consensus Epley/Brzycki <c>e1RM</c> for valid adult <c>1..12</c> rep sets, or <see langword="null"/> when suppressed (<c>Age &lt; 18</c> or <c>Reps &gt; 12</c>).</param>
/// <param name="PainFlag">Indicates whether pain was flagged on this set.</param>
/// <param name="PainLocation">Optional anatomical pain location.</param>
/// <param name="PainSeverity">Optional pain severity (<c>1..10</c>).</param>
/// <param name="PainNotes">Optional pain notes.</param>
public sealed record WorkoutSetRecordDto(
    Guid WorkoutSetId,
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
    decimal TonnageKg,
    decimal? EstimatedOneRepMaxKg,
    bool PainFlag,
    string? PainLocation,
    int? PainSeverity,
    string? PainNotes);
