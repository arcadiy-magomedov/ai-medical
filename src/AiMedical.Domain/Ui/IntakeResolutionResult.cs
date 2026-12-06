namespace AiMedical.Domain.Ui;

/// <summary>
/// Result of <c>TryResolveIntakeSessionAtomicallyAsync</c>.
/// </summary>
/// <param name="Outcome">CAS winner/loser classification.</param>
/// <param name="UpdatedSession">Reloaded <see cref="UiSessionRecord"/> if found.</param>
/// <param name="PersistedSubmission">Newly persisted <see cref="PatientIntakeSubmissionRecord"/> when <paramref name="Outcome"/> is <see cref="IntakeCasOutcome.Won"/> and answers were supplied.</param>
public sealed record IntakeResolutionResult(
    IntakeCasOutcome Outcome,
    UiSessionRecord? UpdatedSession,
    PatientIntakeSubmissionRecord? PersistedSubmission);
