namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Identifies the role-separated specialist or <c>OnAgentStop</c> verifier agent executing an <see cref="AgentTurnRequest"/>.
/// </summary>
public enum AgentRoleKind
{
    /// <summary>
    /// MARC Stage 1 clinical intake, elicitation, and specialist routing agent.
    /// </summary>
    ClinicalTriageRouter = 0,

    /// <summary>
    /// MARC Stage 2 deterministic laboratory, unit-conversion, longitudinal trend, and assay-interference analyst.
    /// </summary>
    ClinicalLabAnalyst = 1,

    /// <summary>
    /// MARC Stage 3 Endocrinology &amp; Metabolic domain specialist (glycemic phenotyping, MODY vs T2D/T1D, lipids, thyroid).
    /// </summary>
    SpecialistEndocrinology = 2,

    /// <summary>
    /// MARC Stage 3 Gastroenterology, Hepatobiliary &amp; Clinical Nutrition specialist (celiac + total IgA, bile acid diarrhea, R-factor).
    /// </summary>
    SpecialistGastroenterology = 3,

    /// <summary>
    /// MARC Stage 3 Dermatology &amp; Trichology specialist (perioral dermatitis steroid-rebound, telogen effluvium, biotin warning).
    /// </summary>
    SpecialistDermatology = 4,

    /// <summary>
    /// MARC Stage 3 Pediatrics specialist (<c>Age &lt; 18</c>; mandatory CALIPER norms, osteoblastic ALP, Bedside Schwartz, WHO/CDC LMS).
    /// </summary>
    SpecialistPediatrics = 5,

    /// <summary>
    /// MARC Stage 4 citation-bound clinical synthesis and non-sycophantic patient communicator.
    /// </summary>
    ClinicalSynthesis = 6,

    /// <summary>
    /// Independent cross-model <c>OnAgentStop</c> NLI entailment and pediatric/safety verifier (opt-in).
    /// </summary>
    ClinicalEntailmentVerifier = 7,

    /// <summary>
    /// Multimodal clinical visual inspection and photographed/scanned document extraction agent.
    /// </summary>
    ClinicalVisionIntake = 10,

    /// <summary>
    /// Management reasoning agent with internal specialist routing (<see cref="Clinical.InternalSpecialistRouter"/>).
    /// </summary>
    ClinicalConsultation = 11,

    /// <summary>Low-latency dialogue, targeted record lookup and escalation to clinical management.</summary>
    ClinicalDialogue = 12,
}
