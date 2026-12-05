using AiMedical.Domain.Training;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Abstractions;

namespace AiMedical.Harness.Training;

/// <summary>
/// Orchestrates the Personal Trainer specialist harness bound exclusively to <see cref="ITrainerPatientScope"/>
/// (zero <c>IPatientClinicalScope</c> or clinical write access), enforcing deterministic <see cref="decimal"/>
/// workout analytics, exertional red-flag stops, and the mechanical <c>OnAgentStop</c> <see cref="PersonalTrainerSafetyGate"/>.
/// </summary>
public interface IPersonalTrainerHarnessOrchestrator
{
    /// <summary>
    /// Executes a complete, PII-scrubbed, safety-gated Personal Trainer turn for the athlete pinned in <paramref name="scope"/>.
    /// </summary>
    /// <param name="scope">Least-privilege Personal Trainer patient scope.</param>
    /// <param name="userMessage">Raw user message in English, Russian, or Czech.</param>
    /// <param name="elicitationBridge">Optional interactive clarification callback.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases to scrub and blocklist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A verified <see cref="PersonalTrainerTurnResultDto"/>.</returns>
    Task<PersonalTrainerTurnResultDto> ExecuteTurnAsync(
        ITrainerPatientScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge = null,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames, consultationBroker: null, progressSink: null, ct);

    /// <summary>
    /// Executes a complete, PII-scrubbed, safety-gated Personal Trainer turn with optional local specialist consultation
    /// (General Physician, Diabetologist, Nutritionist) and live streaming draft progress reporting.
    /// </summary>
    /// <param name="scope">Least-privilege Personal Trainer patient scope.</param>
    /// <param name="userMessage">Raw user message in English, Russian, or Czech.</param>
    /// <param name="elicitationBridge">Optional interactive clarification callback.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases to scrub and blocklist.</param>
    /// <param name="consultationBroker">Optional bounded local specialist-to-specialist consultation broker.</param>
    /// <param name="progressSink">Optional real-time draft streaming progress sink.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A verified <see cref="PersonalTrainerTurnResultDto"/>.</returns>
    Task<PersonalTrainerTurnResultDto> ExecuteTurnAsync(
        ITrainerPatientScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            consultationBroker,
            progressSink,
            miniAppIntakeBridge: null,
            resolvedIntakeSubmission: null,
            ct);

    /// <summary>
    /// Executes or resumes a Personal Trainer turn with optional <see cref="IMiniAppIntakeBridge"/> and post-intake submission (<c>SPEC-13</c>).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit consultation broker, progress sink, and SPEC-13 Mini App intake parameters.")]
    Task<PersonalTrainerTurnResultDto> ExecuteTurnAsync(
        ITrainerPatientScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        IMiniAppIntakeBridge? miniAppIntakeBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission = null,
        CancellationToken ct = default);

    /// <summary>
    /// Deterministically parses natural-language workout feedback (<c>EN</c>/<c>RU</c>/<c>CS</c>), computes exact
    /// <see cref="decimal"/> tonnage and rep-capped Epley/Brzycki <c>e1RM</c> metrics, and logs the workout via <paramref name="scope"/>.
    /// </summary>
    /// <param name="scope">Least-privilege Personal Trainer patient scope.</param>
    /// <param name="rawWorkoutFeedback">Natural-language workout description (for example, <c>"did 3 sets of 10 reps of romanian dead lift 80kg"</c>).</param>
    /// <param name="routineId">Optional linked routine UUIDv7.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases to scrub and blocklist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="WorkoutLogSummaryDto"/> with exact <see cref="decimal"/> metrics.</returns>
    Task<WorkoutLogSummaryDto> LogWorkoutFeedbackAsync(
        ITrainerPatientScope scope,
        string rawWorkoutFeedback,
        Guid? routineId = null,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default);

    /// <summary>
    /// Applies an inline workout-set edit or pain annotation via <see cref="ITrainerPatientScope.UpdateWorkoutSetAsync"/>.
    /// </summary>
    /// <param name="scope">Least-privilege Personal Trainer patient scope.</param>
    /// <param name="request">Set update payload.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases to scrub and blocklist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The recomputed <see cref="WorkoutSetUpdatedDto"/>.</returns>
    Task<WorkoutSetUpdatedDto> UpdateWorkoutSetInlineAsync(
        ITrainerPatientScope scope,
        UpdateWorkoutSetRequestDto request,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default);

    /// <summary>
    /// Creates or updates the athlete's active training goal via <see cref="ITrainerPatientScope.SetTrainingGoalAsync"/>.
    /// </summary>
    /// <param name="scope">Least-privilege Personal Trainer patient scope.</param>
    /// <param name="request">Goal configuration payload.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases to scrub and blocklist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="TrainingGoalDto"/>.</returns>
    Task<TrainingGoalDto> SetTrainingGoalAsync(
        ITrainerPatientScope scope,
        SetTrainingGoalRequestDto request,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default);
}
