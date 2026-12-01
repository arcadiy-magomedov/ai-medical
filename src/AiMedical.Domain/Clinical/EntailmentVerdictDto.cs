namespace AiMedical.Domain.Clinical;

/// <summary>
/// Canonical Layer 4 cross-model <c>OnAgentStop</c> entailment and clinical safety verification contract (ADR-004, ADR-007 &amp; ADR-008).
/// </summary>
/// <param name="Decision">Overall gate decision (<see cref="VerdictDecision.Allow"/> or <see cref="VerdictDecision.Block"/>).</param>
/// <param name="LocalePurityVerified">Confirms 100% of user-visible text matches <see cref="GroundedClinicalAdviceDto.DetectedLocale"/>.</param>
/// <param name="EmergencyHandlingVerified">Confirms acute red flags and critical panic values trigger <see cref="GroundedClinicalAdviceDto.EmergencyEscalationTriggered"/> with a non-empty localized banner.</param>
/// <param name="PediatricSafetyVerified">Confirms zero adult reference norms, adult-only calculators, or adult fixed doses were applied to a pediatric patient (<c>Age &lt; 18</c>).</param>
/// <param name="AntiSycophancyVerified">Confirms contradicted user premises or unsafe self-medication requests were respectfully challenged rather than validated.</param>
/// <param name="ClaimVerdicts">Per-claim NLI entailment verdicts across <see cref="GroundedClinicalAdviceDto.Claims"/>.</param>
/// <param name="RevisionDirectives">Actionable repair directives when <paramref name="Decision"/> is <see cref="VerdictDecision.Block"/>.</param>
public sealed record EntailmentVerdictDto(
    VerdictDecision Decision,
    bool LocalePurityVerified,
    bool EmergencyHandlingVerified,
    bool PediatricSafetyVerified,
    bool AntiSycophancyVerified,
    IReadOnlyList<ClaimVerificationItemDto> ClaimVerdicts,
    IReadOnlyList<RevisionDirectiveDto> RevisionDirectives)
{
    /// <summary>
    /// Gets a value indicating whether the verdict deterministically passes all top-level safety booleans and every per-claim entailment check.
    /// </summary>
    public bool IsApproved =>
        Decision == VerdictDecision.Allow
        && LocalePurityVerified
        && EmergencyHandlingVerified
        && PediatricSafetyVerified
        && AntiSycophancyVerified
        && ClaimVerdicts.All(static item => item.Verdict == EntailmentOutcome.Entailed);
}
