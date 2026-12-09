using AiMedical.Domain.Training;
using AiMedical.Domain.Ui;

namespace AiMedical.Harness.Training;

/// <summary>
/// Final safety-verified result of a Personal Trainer specialist turn.
/// </summary>
/// <param name="DetectedLocale">Detected user turn locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
/// <param name="CoachingMessageLocalized">Verified localized coaching message.</param>
/// <param name="VerifiedRoutineProposal">Safety-approved <see cref="TrainingRoutineProposalDto"/> (or stop-activity proposal on red flag; <see langword="null"/> if routine was blocked or not requested).</param>
/// <param name="SavedRoutine">Persistence confirmation from <see cref="ITrainerPatientScope.SaveTrainingRoutineAsync"/> when a safe non-red-flag routine was saved.</param>
/// <param name="LoggedWorkout">Optional deterministic workout summary when natural-language workout feedback was logged in this turn.</param>
/// <param name="SafetyVerdict">Final <see cref="TrainerSafetyVerdictDto"/> emitted by <c>PersonalTrainerSafetyGate</c>.</param>
/// <param name="ExertionalRedFlags">Deterministic exertional red-flag screening outcome.</param>
/// <param name="DisclaimerText">Localized non-rehabilitative Personal Trainer safety disclaimer.</param>
/// <param name="UsedDeterministicSafeFallback">True when bounded revision failed verification and unsafe routine prescription was suppressed.</param>
/// <param name="VerifierRevisionAttempts">Number of bounded revision passes executed (<c>0</c> or <c>1</c>).</param>
/// <param name="PendingIntakeForm">Optional catalog-backed <see cref="IntakeFormRequestDto"/> when the turn parked for Mini App intake.</param>
public sealed record PersonalTrainerTurnResultDto(
    string DetectedLocale,
    string CoachingMessageLocalized,
    TrainingRoutineProposalDto? VerifiedRoutineProposal,
    TrainingRoutineSavedDto? SavedRoutine,
    WorkoutLogSummaryDto? LoggedWorkout,
    TrainerSafetyVerdictDto SafetyVerdict,
    ExertionalRedFlagDetectionResult ExertionalRedFlags,
    string DisclaimerText,
    bool UsedDeterministicSafeFallback,
    int VerifierRevisionAttempts,
    IntakeFormRequestDto? PendingIntakeForm = null);
