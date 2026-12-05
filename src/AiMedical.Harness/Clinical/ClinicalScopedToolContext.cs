using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Steward;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Patient-pinned execution context captured in C# closures by <see cref="ClinicalScopedToolFactory"/> so zero
/// <c>userId</c> or <c>patientId</c> parameters are ever exposed on any <c>AIFunction</c> tool schema.
/// </summary>
/// <param name="Scope">Verified patient-pinned clinical repository scope.</param>
/// <param name="Ledger">In-turn provenance and record ledger.</param>
/// <param name="EvidenceProvider">PHI-firewalled biomedical evidence provider.</param>
/// <param name="PhiFirewall">Outbound PHI query firewall.</param>
/// <param name="PiiScrubber">Pre-inference civil PII scrubber.</param>
/// <param name="KnownPatientNames">Blocklisted patient display/legal names and aliases.</param>
/// <param name="TimeProvider">Deterministic clock source.</param>
public sealed record ClinicalScopedToolContext(
    IPatientClinicalScope Scope,
    ClinicalTurnLedger Ledger,
    IBiomedicalEvidenceProvider EvidenceProvider,
    IOutboundPhiQueryFirewall PhiFirewall,
    LlmPromptPiiScrubber PiiScrubber,
    IReadOnlySet<string> KnownPatientNames,
    TimeProvider TimeProvider)
{
    /// <summary>
    /// Gets or initializes the optional multilingual LOINC and RxNorm ontology lookup catalog.
    /// </summary>
    public ILoincRxNormCatalog? OntologyCatalog { get; init; }

    /// <summary>
    /// Gets or initializes the active local specialist persona (defaults to <see cref="SpecialistPersonaKind.GeneralPhysician"/>).
    /// </summary>
    public SpecialistPersonaKind ActivePersona { get; init; } = SpecialistPersonaKind.GeneralPhysician;

    /// <summary>
    /// Gets or initializes the optional bounded local persona consultation broker for specialist-to-specialist collaboration.
    /// </summary>
    public ISpecialistConsultationBroker? ConsultationBroker { get; init; }

    /// <summary>
    /// Gets or initializes the optional real-time streaming progress sink.
    /// </summary>
    public ITurnProgressSink? ProgressSink { get; init; }

    /// <summary>
    /// Gets or initializes the data-gating flags hiding empty flat record tools when zero rows exist in a domain (<c>SPEC-11</c> Part B.1).
    /// </summary>
    public ClinicalDataDomainAvailability? AvailableDataDomains { get; init; }

    /// <summary>
    /// Gets or initializes the verified <c>Steward 2.0</c> clinical passport hydrated for the turn.
    /// </summary>
    public StewardClinicalPassportDto? StewardPassport { get; init; }

    /// <summary>
    /// Gets or initializes optional metadata-stripped images attached to the current multimodal clinical turn.
    /// </summary>
    public IReadOnlyList<AgentImageAttachment>? ImageAttachments { get; init; }

    /// <summary>
    /// Gets or initializes the detected target locale (<c>en</c>, <c>ru</c>, <c>cs</c>) for localized <c>present_intake_form</c> surfaces.
    /// </summary>
    public string TargetLocale { get; init; } = "en";

    /// <summary>
    /// Gets or initializes the per-turn <see cref="IntakeFormTurnBudget"/> enforcing at most 1 <c>present_intake_form</c> call per turn.
    /// </summary>
    public IntakeFormTurnBudget IntakeBudget { get; init; } = new();

    /// <summary>
    /// Gets or initializes the optional <see cref="IMiniAppIntakeBridge"/> for Mini App session staging or synchronous intake resolution.
    /// </summary>
    public IMiniAppIntakeBridge? MiniAppIntakeBridge { get; init; }
}
