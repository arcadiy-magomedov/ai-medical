using AiMedical.Domain.Clinical;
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
    ClinicalTriagePlanDto? CheckpointedTriagePlan = null);
