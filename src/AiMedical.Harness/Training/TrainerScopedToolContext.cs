using AiMedical.Domain.Ports;
using AiMedical.Domain.Training;
using AiMedical.Grounding.Security;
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
    /// Resolves the case-insensitive patient-name blocklist combining <see cref="LlmPromptPiiScrubber.BaselineKnownNames"/> and <see cref="KnownPatientNames"/>.
    /// </summary>
    /// <returns>A case-insensitive read-only set of patient name strings and name tokens.</returns>
    public IReadOnlySet<string> ResolvePatientNameBlocklist() =>
        LlmPromptPiiScrubber.ExpandKnownPatientNames(PiiScrubber.BaselineKnownNames, KnownPatientNames);
}
