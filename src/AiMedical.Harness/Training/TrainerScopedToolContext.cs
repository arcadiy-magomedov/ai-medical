using AiMedical.Domain.Ports;
using AiMedical.Domain.Training;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Training;

/// <summary>
/// Patient-pinned Personal Trainer tool execution context bound strictly to <see cref="ITrainerPatientScope"/>
/// (with zero clinical mutation or <c>IPatientClinicalScope</c> access and zero <c>userId</c>/<c>patientId</c> tool parameters).
/// </summary>
/// <param name="Scope">Least-privilege Personal Trainer patient scope.</param>
/// <param name="Ledger">In-turn prerequisite and provenance ledger.</param>
/// <param name="EvidenceProvider">PHI-firewalled sports-medicine evidence provider.</param>
/// <param name="PhiFirewall">Outbound PHI query firewall.</param>
/// <param name="PiiScrubber">Pre-inference civil PII scrubber.</param>
/// <param name="TargetLocale">Detected user turn locale.</param>
/// <param name="TimeProvider">Deterministic clock source.</param>
/// <param name="KnownPatientNames">Optional patient display/legal names and aliases blocklisted from prompts and evidence searches.</param>
public sealed record TrainerScopedToolContext(
    ITrainerPatientScope Scope,
    TrainerTurnLedger Ledger,
    IBiomedicalEvidenceProvider EvidenceProvider,
    IOutboundPhiQueryFirewall PhiFirewall,
    LlmPromptPiiScrubber PiiScrubber,
    string TargetLocale,
    TimeProvider TimeProvider,
    IReadOnlyCollection<string>? KnownPatientNames = null)
{
    /// <summary>
    /// Gets or initializes the optional bounded local persona consultation broker so Personal Trainer can consult
    /// General Physician, Diabetologist, or Nutritionist locally without acquiring clinical write access.
    /// </summary>
    public ISpecialistConsultationBroker? ConsultationBroker { get; init; }

    /// <summary>
    /// Gets or initializes the optional real-time streaming progress sink.
    /// </summary>
    public ITurnProgressSink? ProgressSink { get; init; }

    /// <summary>
    /// Gets or initializes the per-turn <see cref="IntakeFormTurnBudget"/> enforcing at most 1 <c>present_intake_form</c> call per turn.
    /// </summary>
    public IntakeFormTurnBudget IntakeBudget { get; init; } = new();

    /// <summary>
    /// Gets or initializes the optional <see cref="IMiniAppIntakeBridge"/> for Mini App session staging or synchronous intake resolution.
    /// </summary>
    public IMiniAppIntakeBridge? MiniAppIntakeBridge { get; init; }

    /// <summary>
    /// Resolves the case-insensitive patient-name blocklist combining <see cref="LlmPromptPiiScrubber.BaselineKnownNames"/> and <see cref="KnownPatientNames"/>.
    /// </summary>
    /// <returns>A case-insensitive read-only set of patient name strings and name tokens.</returns>
    public IReadOnlySet<string> ResolvePatientNameBlocklist() =>
        LlmPromptPiiScrubber.ExpandKnownPatientNames(PiiScrubber.BaselineKnownNames, KnownPatientNames);
}
