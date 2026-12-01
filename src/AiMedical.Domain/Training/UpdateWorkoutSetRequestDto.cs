namespace AiMedical.Domain.Training;

/// <summary>
/// Verbatim <c>specs/02</c> Section 3.1 request contract for inline <c>[Edit Set]</c> and <c>[Flag Pain]</c> updates via <see cref="ITrainerPatientScope.UpdateWorkoutSetAsync"/>.
/// </summary>
/// <param name="WorkoutSetId">UUIDv7 identifier of the target <c>workout_sets</c> row owned by the scoped patient.</param>
/// <param name="Reps">Optional updated repetition count (<c>0..1000</c>).</param>
/// <param name="LoadKg">Optional updated external load in kilograms (<see cref="decimal"/>, never <see cref="double"/>).</param>
/// <param name="DurationSeconds">Optional updated duration in seconds (<c>1..86400</c>).</param>
/// <param name="DistanceMeters">Optional updated distance in meters (<see cref="decimal"/>).</param>
/// <param name="Rir">Optional updated repetitions in reserve (<c>0..10</c>).</param>
/// <param name="Rpe">Optional updated perceived exertion (<c>1.0m..10.0m</c>).</param>
/// <param name="PainFlag">Optional updated pain flag.</param>
/// <param name="PainLocation">Optional updated anatomical pain location.</param>
/// <param name="PainSeverity">Optional updated pain severity (<c>1..10</c> when present).</param>
/// <param name="PainNotes">Optional updated pain notes.</param>
public sealed record UpdateWorkoutSetRequestDto(
    Guid WorkoutSetId,
    int? Reps,
    decimal? LoadKg,
    int? DurationSeconds,
    decimal? DistanceMeters,
    int? Rir,
    decimal? Rpe,
    bool? PainFlag,
    string? PainLocation,
    int? PainSeverity,
    string? PainNotes);
