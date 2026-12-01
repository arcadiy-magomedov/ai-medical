using AiMedical.Domain.Training;

namespace AiMedical.Harness.Training;

/// <summary>
/// Structured candidate response emitted by <c>PersonalTrainerCoach</c> prior to mechanical <c>OnAgentStop</c>
/// <c>PersonalTrainerSafetyGate</c> verification and <c>SaveTrainingRoutineAsync</c> persistence.
/// </summary>
/// <param name="TargetLocale">Target two-letter user locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
/// <param name="CoachingMessageLocalized">Localized coaching feedback authored 100% in <paramref name="TargetLocale"/>.</param>
/// <param name="ProposedRoutine">Optional structured <see cref="TrainingRoutineProposalDto"/> when prescribing or updating a routine.</param>
/// <param name="DisclaimerText">Localized non-rehabilitative Personal Trainer safety disclaimer.</param>
public sealed record PersonalTrainerAgentDraftDto(
    string TargetLocale,
    string CoachingMessageLocalized,
    TrainingRoutineProposalDto? ProposedRoutine,
    string DisclaimerText);
