namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Normalized workout-session input for <see cref="TrainingAnalyticsCalculator"/> using exact <see cref="decimal"/> quantities.
/// </summary>
/// <param name="WorkoutSessionId">Identifier of the workout session.</param>
/// <param name="PerformedAtUtc">UTC timestamp when the session was performed.</param>
/// <param name="DurationMinutes">Optional session duration in minutes (<c>1..720</c>).</param>
/// <param name="PerceivedReadiness">Optional pre-session readiness score (<c>1..10</c>).</param>
/// <param name="SessionRpe">Optional overall session RPE (<c>1..10</c>).</param>
/// <param name="BodyweightKg">Optional athlete bodyweight in kilograms (<see cref="decimal"/>).</param>
/// <param name="Sets">Ordered sets performed during the session.</param>
public sealed record WorkoutSessionCalculationInput(
    string WorkoutSessionId,
    DateTimeOffset PerformedAtUtc,
    int? DurationMinutes,
    int? PerceivedReadiness,
    int? SessionRpe,
    decimal? BodyweightKg,
    IReadOnlyList<WorkoutSetCalculationInput> Sets);
