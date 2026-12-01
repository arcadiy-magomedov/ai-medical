namespace AiMedical.Domain.Training;

/// <summary>
/// Result contract returned by <see cref="ITrainerPatientScope.UpdateWorkoutSetAsync"/> with recomputed <see cref="decimal"/> set and session metrics.
/// </summary>
/// <param name="WorkoutSessionId">Owning workout session UUIDv7 identifier.</param>
/// <param name="UpdatedSet">Updated set snapshot with recomputed tonnage and <c>e1RM</c>.</param>
/// <param name="UpdatedSessionTonnageKg">Recomputed total session tonnage in kilograms (<see cref="decimal"/>).</param>
/// <param name="CalculationProvenanceId">Deterministic calculation provenance identifier.</param>
public sealed record WorkoutSetUpdatedDto(
    Guid WorkoutSessionId,
    WorkoutSetRecordDto UpdatedSet,
    decimal UpdatedSessionTonnageKg,
    string CalculationProvenanceId);
