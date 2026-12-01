namespace AiMedical.Domain.Training;

/// <summary>
/// Least-privilege Personal Trainer port interface matching <c>specs/02</c> Section 3.1 verbatim (ADR-009 &amp; ADR-010).
/// Intentionally does NOT inherit from <see cref="Clinical.IPatientClinicalScope"/> and exposes zero clinical mutation or encrypted blob methods.
/// </summary>
public interface ITrainerPatientScope
{
    /// <summary>
    /// Gets the server-verified <see cref="TrainerExecutionScope"/> (<c>TopicPurpose == TopicPurpose.PersonalTrainer</c>; <c>MessageThreadId &gt; 0</c>).
    /// </summary>
    TrainerExecutionScope ExecutionScope { get; }

    /// <summary>
    /// Reads the patient's active <c>training_goals</c> row, or <see langword="null"/> if none is active.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The active <see cref="TrainingGoalDto"/>, or <see langword="null"/>.</returns>
    Task<TrainingGoalDto?> GetActiveTrainingGoalAsync(CancellationToken ct);

    /// <summary>
    /// Inserts or updates the active <c>training_goals</c> row strictly for the pinned patient.
    /// </summary>
    /// <param name="request">Goal configuration payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="TrainingGoalDto"/>.</returns>
    Task<TrainingGoalDto> SetTrainingGoalAsync(SetTrainingGoalRequestDto request, CancellationToken ct);

    /// <summary>
    /// Persists a logged workout session and its normalized sets (<c>workout_sessions</c> + <c>workout_sets</c>) with deterministic <see cref="decimal"/> metrics.
    /// </summary>
    /// <param name="request">Workout session and set payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="WorkoutSessionLoggedDto"/> confirmation summary.</returns>
    Task<WorkoutSessionLoggedDto> LogWorkoutSessionAsync(LogWorkoutSessionRequestDto request, CancellationToken ct);

    /// <summary>
    /// Applies inline <c>[Edit Set]</c> or <c>[Flag Pain]</c> corrections to an existing <c>workout_sets</c> row owned by the pinned patient.
    /// </summary>
    /// <param name="request">Set update and pain-annotation payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="WorkoutSetUpdatedDto"/> summary.</returns>
    Task<WorkoutSetUpdatedDto> UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct);

    /// <summary>
    /// Mandatory pre-prescription step: computes deterministic <see cref="decimal"/> longitudinal progression, <c>ACWR</c>, volume-spike, and pain-regression analytics.
    /// </summary>
    /// <param name="lookbackDays">Rolling lookback window in days.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The deterministic <see cref="TrainingDiaryAnalysisDto"/>.</returns>
    Task<TrainingDiaryAnalysisDto> GetTrainingDiaryAnalysisAsync(int lookbackDays, CancellationToken ct);

    /// <summary>
    /// Mandatory pre-prescription step: retrieves the curated, PII-scrubbed, strictly read-only clinical and orthopedic safety profile for the pinned patient.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The read-only <see cref="ReadOnlyMedicalTrainingProfileDto"/>.</returns>
    Task<ReadOnlyMedicalTrainingProfileDto> GetReadOnlyMedicalTrainingProfileAsync(CancellationToken ct);

    /// <summary>
    /// Atomically persists a safety-verified <see cref="TrainingRoutineProposalDto"/> in <c>training_routines</c> and supersedes any prior active routine.
    /// </summary>
    /// <param name="proposal">Validated routine proposal DTO.</param>
    /// <param name="medicalConstraintsSnapshotJson">Canonical JSON snapshot captured from <see cref="GetReadOnlyMedicalTrainingProfileAsync"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="TrainingRoutineSavedDto"/>.</returns>
    Task<TrainingRoutineSavedDto> SaveTrainingRoutineAsync(
        TrainingRoutineProposalDto proposal,
        string medicalConstraintsSnapshotJson,
        CancellationToken ct);
}
