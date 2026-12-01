namespace AiMedical.Domain.Training;

/// <summary>
/// Confirmation payload returned after persisting a workout session and its normalized sets via <see cref="ITrainerPatientScope.LogWorkoutSessionAsync"/>.
/// </summary>
/// <param name="WorkoutSessionId">Canonical UUIDv7 workout session identifier.</param>
/// <param name="PerformedAtUtc">UTC timestamp when the session was performed.</param>
/// <param name="TotalSessionTonnageKg">Exact <see cref="decimal"/> total session tonnage in kilograms.</param>
/// <param name="BodyweightKg">Optional recorded bodyweight in kilograms.</param>
/// <param name="Sets">Persisted <see cref="WorkoutSetRecordDto"/> rows with computed metrics.</param>
/// <param name="CalculationProvenanceId">Deterministic provenance identifier for the computed session metrics.</param>
/// <param name="RoutineId">Optional linked routine UUIDv7.</param>
public sealed record WorkoutSessionLoggedDto(
    Guid WorkoutSessionId,
    DateTimeOffset PerformedAtUtc,
    decimal TotalSessionTonnageKg,
    decimal? BodyweightKg,
    IReadOnlyList<WorkoutSetRecordDto> Sets,
    string CalculationProvenanceId,
    Guid? RoutineId = null);
