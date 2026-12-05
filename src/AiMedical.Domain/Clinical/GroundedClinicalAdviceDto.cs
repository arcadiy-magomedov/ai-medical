namespace AiMedical.Domain.Clinical;

/// <summary>
/// Canonical Layer 3 structured <c>ResponseSchema</c> contract for clinical specialist synthesis (ADR-004, ADR-005 &amp; ADR-007).
/// </summary>
/// <param name="DetectedLocale">BCP-47 language tag of the user's active turn (for example, <c>ru</c>, <c>en</c>, <c>cs</c>); all prose fields must match this language.</param>
/// <param name="EmergencyEscalationTriggered">Indicates whether an acute clinical red flag or critical panic lab threshold requires immediate emergency care escalation.</param>
/// <param name="EmergencyEscalationBanner">Localized urgent emergency care directive (for example, calling <c>112</c> / <c>155</c> / <c>911</c>) required whenever <paramref name="EmergencyEscalationTriggered"/> is <see langword="true"/>.</param>
/// <param name="Claims">Ordered citation-bound clinical claims (zero unbound narrative prose permitted outside structured fields).</param>
/// <param name="ClarifyingQuestions">Localized clarifying anamnesis or physician follow-up questions.</param>
/// <param name="DisclaimerText">Localized non-diagnostic / non-SaMD clinical safety disclaimer.</param>
/// <param name="PremiseEvaluation">Optional explicit evaluation when the user proposed a diagnostic or self-medication hypothesis.</param>
/// <param name="RequestedCharts">Optional in-memory longitudinal chart specifications to attach.</param>
/// <param name="SpecialistReferrals">Optional structured primary-care specialist referrals (<c>SPEC-14</c>).</param>
public sealed record GroundedClinicalAdviceDto(
    string DetectedLocale,
    bool EmergencyEscalationTriggered,
    string? EmergencyEscalationBanner,
    IReadOnlyList<ClinicalClaimDto> Claims,
    IReadOnlyList<string> ClarifyingQuestions,
    string DisclaimerText,
    UserPremiseEvaluationDto? PremiseEvaluation = null,
    IReadOnlyList<ClinicalChartRequestDto>? RequestedCharts = null,
    IReadOnlyList<SpecialistReferralDto>? SpecialistReferrals = null);
