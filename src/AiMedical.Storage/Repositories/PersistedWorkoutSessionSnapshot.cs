using AiMedical.Domain.Training;

namespace AiMedical.Storage.Repositories;

/// <summary>
/// Snapshot of a persisted workout session and its normalized sets passed to optional custom diary analytics callbacks.
/// </summary>
/// <param name="WorkoutSessionId">Canonical UUIDv7 workout session identifier.</param>
/// <param name="PerformedAtUtc">UTC session performance timestamp.</param>
/// <param name="DurationMinutes">Optional duration in minutes.</param>
/// <param name="PerceivedReadiness">Optional readiness score (<c>1..10</c>).</param>
/// <param name="SessionRpe">Optional session RPE (<c>1..10</c>).</param>
/// <param name="BodyweightKg">Optional bodyweight in kilograms (<see cref="decimal"/>).</param>
/// <param name="Sets">Ordered persisted <see cref="WorkoutSetRecordDto"/> entries.</param>
public sealed record PersistedWorkoutSessionSnapshot(
    Guid WorkoutSessionId,
    DateTimeOffset PerformedAtUtc,
    int? DurationMinutes,
    int? PerceivedReadiness,
    int? SessionRpe,
    decimal? BodyweightKg,
    IReadOnlyList<WorkoutSetRecordDto> Sets);
