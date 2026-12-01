namespace AiMedical.Domain.Training;

/// <summary>
/// Patient-pinned request contract for persisting a logged workout session and its normalized sets via <see cref="ITrainerPatientScope.LogWorkoutSessionAsync"/>.
/// </summary>
/// <param name="PerformedAtUtc">UTC timestamp when the workout session was performed.</param>
/// <param name="RawUserFeedback">Verbatim user message describing the performed workout.</param>
/// <param name="Sets">Ordered performed sets expanded into individual <see cref="LoggedWorkoutSetInputDto"/> items.</param>
/// <param name="RoutineId">Optional linked <c>training_routines.routine_id</c> UUIDv7.</param>
/// <param name="DurationMinutes">Optional session duration in minutes (<c>1..720</c>).</param>
/// <param name="PerceivedReadiness">Optional pre-session readiness score (<c>1..10</c>).</param>
/// <param name="SessionRpe">Optional global session RPE (<c>1..10</c>).</param>
/// <param name="BodyweightKg">Optional session bodyweight in kilograms (<c>0.3m..450.0m</c>).</param>
/// <param name="Notes">Optional session coaching or recovery notes.</param>
public sealed record LogWorkoutSessionRequestDto(
    DateTimeOffset PerformedAtUtc,
    string RawUserFeedback,
    IReadOnlyList<LoggedWorkoutSetInputDto> Sets,
    Guid? RoutineId = null,
    int? DurationMinutes = null,
    int? PerceivedReadiness = null,
    int? SessionRpe = null,
    decimal? BodyweightKg = null,
    string? Notes = null);
