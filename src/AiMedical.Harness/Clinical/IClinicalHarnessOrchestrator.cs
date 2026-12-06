using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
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
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            SpecialistPersonaKind.GeneralPhysician,
            consultationBroker: null,
            progressSink: null,
            ct);

    /// <summary>
    /// Executes a complete, PII-scrubbed, citation-verified clinical/specialty turn for a chosen local <see cref="SpecialistPersonaKind"/>
    /// (for example, General Physician, Diabetologist, or Nutritionist) with optional local specialist consultation and live draft streaming.
    /// </summary>
    /// <param name="scope">Server-verified patient clinical scope (zero cross-patient access).</param>
    /// <param name="userMessage">Raw user message in English, Russian, or Czech.</param>
    /// <param name="elicitationBridge">Optional interactive clarification callback.</param>
    /// <param name="knownPatientNames">Optional household and verified document header names to scrub and blocklist.</param>
    /// <param name="activePersona">Active local specialist persona framing the consultation.</param>
    /// <param name="consultationBroker">Optional bounded local specialist-to-specialist consultation broker.</param>
    /// <param name="progressSink">Optional real-time draft streaming progress sink.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A verified <see cref="ClinicalTurnResultDto"/> ready for localized presentation.</returns>
    Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ISpecialistConsultationBroker? consultationBroker = null,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            activePersona,
            consultationBroker,
            progressSink,
            imageAttachments: null,
            ct);

    /// <summary>
    /// Executes a complete, PII-scrubbed, citation-verified clinical/specialty turn with optional sanitized in-memory image attachments
    /// (for example, a dermatologic skin rash photo or clinical physical finding).
    /// </summary>
    /// <param name="scope">Server-verified patient clinical scope.</param>
    /// <param name="userMessage">Raw user message or visual consultation prompt.</param>
    /// <param name="elicitationBridge">Optional interactive clarification callback.</param>
    /// <param name="knownPatientNames">Optional household and verified document header names to scrub and blocklist.</param>
    /// <param name="activePersona">Active local specialist persona framing the consultation.</param>
    /// <param name="consultationBroker">Optional bounded local specialist-to-specialist consultation broker.</param>
    /// <param name="progressSink">Optional real-time draft streaming progress sink.</param>
    /// <param name="imageAttachments">Optional metadata-stripped images inspected directly by vision-capable clinical roles.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A verified <see cref="ClinicalTurnResultDto"/> ready for localized presentation.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit persona, consultation broker, progress sink, and multimodal image attachments on clinical turn orchestration.")]
    Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        IReadOnlyList<AgentImageAttachment>? imageAttachments,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            activePersona,
            consultationBroker,
            progressSink,
            imageAttachments,
            miniAppIntakeBridge: null,
            resolvedIntakeSubmission: null,
            checkpointedTriagePlan: null,
            ct);

    /// <summary>
    /// Executes or resumes a clinical/specialty turn with optional <see cref="IMiniAppIntakeBridge"/> and post-intake
    /// <see cref="PatientIntakeSubmissionRecord"/> + <see cref="ClinicalTriagePlanDto"/> resumption (<c>SPEC-13</c> Sections 5.1 &amp; 5.3).
    /// </summary>
    /// <param name="scope">Server-verified patient clinical scope.</param>
    /// <param name="userMessage">Raw user message.</param>
    /// <param name="elicitationBridge">Optional interactive clarification callback.</param>
    /// <param name="knownPatientNames">Optional household patient names for PII scrubbing.</param>
    /// <param name="activePersona">Active local specialist persona.</param>
    /// <param name="consultationBroker">Optional local specialist consultation broker.</param>
    /// <param name="progressSink">Optional streaming progress sink.</param>
    /// <param name="imageAttachments">Optional metadata-stripped image attachments.</param>
    /// <param name="miniAppIntakeBridge">Optional Mini App intake form bridge.</param>
    /// <param name="resolvedIntakeSubmission">Optional persisted <c>intake-&lt;uuid&gt;</c> submission when resuming a parked turn.</param>
    /// <param name="checkpointedTriagePlan">Optional Stage 1 triage plan recovered from <c>background_jobs.checkpoint_json</c>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Verified <see cref="ClinicalTurnResultDto"/>.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit persona, consultation broker, progress sink, multimodal attachments, and SPEC-13 Mini App intake resumption parameters.")]
    Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        IReadOnlyList<AgentImageAttachment>? imageAttachments,
        IMiniAppIntakeBridge? miniAppIntakeBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission = null,
        ClinicalTriagePlanDto? checkpointedTriagePlan = null,
        CancellationToken ct = default);

    /// <summary>
    /// Inspects one or more metadata-stripped clinical photos or scanned document pages via <see cref="AgentModelSlot.PrimaryVision"/>,
    /// classifying physical/dermatologic findings vs photographed lab/clinical documents and scrubbing civil PII.
    /// </summary>
    /// <param name="scope">Server-verified patient clinical scope.</param>
    /// <param name="imageAttachments">Sanitized in-memory image buffers.</param>
    /// <param name="userCaption">Optional user message/caption accompanying the upload.</param>
    /// <param name="knownPatientNames">Optional household patient names for PII scrubbing.</param>
    /// <param name="progressSink">Optional streaming progress sink.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Sanitized <see cref="ClinicalVisionIntakeResultDto"/>.</returns>
    Task<ClinicalVisionIntakeResultDto> AnalyzeUploadedImagesAsync(
        IPatientClinicalScope scope,
        IReadOnlyList<AgentImageAttachment> imageAttachments,
        string? userCaption = null,
        IReadOnlyCollection<string>? knownPatientNames = null,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default);
}
