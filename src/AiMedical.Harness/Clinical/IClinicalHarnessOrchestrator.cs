using AiMedical.Domain.Clinical;
using AiMedical.Harness.Abstractions;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Orchestrates the MARC role-separated clinical specialist topology (Intake &amp; Triage Router, Lab &amp; Longitudinal Analyst,
/// selective Domain Specialists with automatic Pediatrics under age 18, Citation-Bound Synthesis, and Cross-Model <c>OnAgentStop</c>
/// <see cref="ClinicalEntailmentGate"/>) strictly over a closure-pinned <see cref="IPatientClinicalScope"/>.
/// </summary>
public interface IClinicalHarnessOrchestrator
{
    /// <summary>
    /// Executes a complete, PII-scrubbed, citation-verified clinical turn for the patient pinned in <paramref name="scope"/>.
    /// </summary>
    /// <param name="scope">Server-verified patient clinical scope (zero cross-patient access).</param>
    /// <param name="userMessage">Raw user message in English, Russian, or Czech.</param>
    /// <param name="elicitationBridge">Optional interactive clarification callback when critical symptom context is missing.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A verified <see cref="ClinicalTurnResultDto"/> ready for localized presentation.</returns>
    Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames: null, ct);

    /// <summary>
    /// Executes a complete, PII-scrubbed, citation-verified clinical turn for the patient pinned in <paramref name="scope"/>
    /// with an explicit household/alias patient-name blocklist.
    /// </summary>
    /// <param name="scope">Server-verified patient clinical scope (zero cross-patient access).</param>
    /// <param name="userMessage">Raw user message in English, Russian, or Czech.</param>
    /// <param name="elicitationBridge">Optional interactive clarification callback when critical symptom context is missing.</param>
    /// <param name="knownPatientNames">Optional household and verified document header names to scrub and blocklist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A verified <see cref="ClinicalTurnResultDto"/> ready for localized presentation.</returns>
    Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct = default);
}
