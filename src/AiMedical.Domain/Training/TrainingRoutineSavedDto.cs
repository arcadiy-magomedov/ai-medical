namespace AiMedical.Domain.Training;

/// <summary>
/// Confirmation payload returned by <see cref="ITrainerPatientScope.SaveTrainingRoutineAsync"/> after atomically persisting a validated routine and superseding any prior active routine.
/// </summary>
/// <param name="RoutineId">Persisted routine UUIDv7 identifier.</param>
/// <param name="GoalId">Linked training goal UUIDv7 identifier.</param>
/// <param name="Status">Persisted <see cref="TrainingRoutineStatus"/> (<see cref="TrainingRoutineStatus.Active"/>).</param>
/// <param name="BasedOnDiaryThroughUtc">Committed diary analysis UTC watermark.</param>
/// <param name="AnalyzedSessionCount">Committed count of analyzed diary sessions.</param>
/// <param name="SavedAtUtc">UTC timestamp when the routine was saved.</param>
/// <param name="SupersededRoutineId">Optional UUIDv7 of the previous active routine transitioned to <see cref="TrainingRoutineStatus.Superseded"/>.</param>
public sealed record TrainingRoutineSavedDto(
    Guid RoutineId,
    Guid GoalId,
    TrainingRoutineStatus Status,
    DateTimeOffset BasedOnDiaryThroughUtc,
    int AnalyzedSessionCount,
    DateTimeOffset SavedAtUtc,
    Guid? SupersededRoutineId = null);
