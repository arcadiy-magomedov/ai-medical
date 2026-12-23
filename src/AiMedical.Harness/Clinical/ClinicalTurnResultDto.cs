using AiMedical.Domain.Clinical;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ui;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Complete result of a MARC multi-specialist clinical turn after <c>OnAgentStop</c> cross-model entailment verification.
/// </summary>
/// <param name="Advice">Verified structured <see cref="GroundedClinicalAdviceDto"/> ready for localized rendering.</param>
/// <param name="FinalVerdict">Final <see cref="EntailmentVerdictDto"/> emitted by <c>ClinicalEntailmentGate</c>.</param>
/// <param name="RedFlags">Deterministic acute emergency and panic-threshold evaluation.</param>
/// <param name="ConsultedSpecialists">Domain specialists consulted during the turn.</param>
/// <param name="UsedDeterministicSafeFallback">True when bounded revision still failed verification and deterministic grounded fallback was emitted.</param>
/// <param name="VerifierRevisionAttempts">Number of synthesis revision passes executed (<c>0</c> or <c>1</c>).</param>
/// <param name="PendingIntakeForm">Optional catalog-backed <see cref="IntakeFormRequestDto"/> when the turn parked for asynchronous Mini App intake (<c>SPEC-13</c> <c>F5</c>).</param>
/// <param name="CheckpointedTriagePlan">Optional Stage 1 <see cref="ClinicalTriagePlanDto"/> saved into <c>background_jobs.checkpoint_json</c> when parked.</param>
public sealed record ClinicalTurnResultDto(
    GroundedClinicalAdviceDto Advice,
    EntailmentVerdictDto FinalVerdict,
    ClinicalRedFlagDetectionResult RedFlags,
    IReadOnlyList<ClinicalSpecialistKind> ConsultedSpecialists,
    bool UsedDeterministicSafeFallback,
    int VerifierRevisionAttempts,
    IntakeFormRequestDto? PendingIntakeForm = null,
    ClinicalTriagePlanDto? CheckpointedTriagePlan = null)
{
    /// <summary>Response path used for client performance reporting.</summary>
    public ClinicalReplyRoute Route { get; init; } = ClinicalReplyRoute.ClinicalReview;

    /// <summary>Private working memory to commit with the verified reply, never sent to the client.</summary>
    public ClinicalConversationState? Conversation { get; init; }

    /// <summary>Whether the user explicitly requested the complete clinical breakdown.</summary>
    public bool IncludeDetails { get; init; }

    /// <summary>Whether to prepare a private plan after delivering a verified clarifying question.</summary>
    public bool PrepareReview { get; init; }

    /// <summary>Authoritative sources cited in an explicit research reply, resolved from retrieved chunks rather than generated URLs.</summary>
    public IReadOnlyList<EvidenceChunk> ResearchSources { get; init; } = [];

    /// <summary>Projects a brief answer without clipping sentences or hiding safety-critical guidance.</summary>
    public IEnumerable<ClinicalClaimDto> VisibleClaims()
    {
        if (IncludeDetails || Advice.EmergencyEscalationTriggered)
        {
            return Advice.Claims;
        }

        ClinicalClaimDto? lead = Advice.Claims.FirstOrDefault(static c => c.Section == ClinicalAdviceSection.Summary)
            ?? (Advice.Claims.Count > 0 ? Advice.Claims[0] : null);
        if (lead is null)
        {
            return [];
        }

        ClinicalClaimDto? nextStep = Advice.Claims.FirstOrDefault(static c => c.Section == ClinicalAdviceSection.ActionPlan);
        return Advice.Claims.Where(c => c == nextStep || c.Kind is ClinicalClaimKind.InterferenceOrSafety or ClinicalClaimKind.PediatricNote)
            .Prepend(lead)
            .DistinctBy(static c => c.Statement, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Asks one question at a time in chat. Do not repeat a question already in the answer.</summary>
    public IEnumerable<string> VisibleQuestions() =>
        Advice.ClarifyingQuestions
            .Where(q => !VisibleClaims().Any(c => c.Statement.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Take(IncludeDetails ? int.MaxValue : 1);
}
