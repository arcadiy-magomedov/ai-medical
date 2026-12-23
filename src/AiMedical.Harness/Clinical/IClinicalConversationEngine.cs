using AiMedical.Domain.Clinical;
using AiMedical.Harness.Abstractions;

namespace AiMedical.Harness.Clinical;

/// <summary>Transport-independent clinical conversation API for authenticated application hosts.</summary>
public interface IClinicalConversationEngine
{
    /// <summary>Responds to one patient message or finalized transcript, optionally with sanitized images.</summary>
    /// <param name="scope">Host-authorized patient records and tools.</param>
    /// <param name="request">User input and trusted server-side context.</param>
    /// <param name="ct">Cancel when the client interrupts the turn.</param>
    /// <returns>A client-safe reply and a separate private checkpoint to persist after delivery.</returns>
    Task<ClinicalConversationResponse> RespondAsync(
        IPatientClinicalScope scope, ClinicalConversationRequest request, CancellationToken ct = default);

    /// <summary>Prepares a private, read-only assessment of the latest completed exchange without contacting the patient.</summary>
    /// <param name="scope">Host-authorized patient records and tools.</param>
    /// <param name="conversation">Last delivered checkpoint.</param>
    /// <param name="knownPatientNames">Additional household aliases for scrubbing.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An approved plan for this checkpoint only, or null if not approved.</returns>
    Task<ClinicalManagementPlan?> PrepareReviewAsync(
        IPatientClinicalScope scope, ClinicalConversationState conversation,
        IReadOnlyCollection<string>? knownPatientNames = null, CancellationToken ct = default);

    /// <summary>Classifies sanitized still images and extracts structured visual observations before clinical review.</summary>
    /// <param name="scope">Host-authorized patient records.</param>
    /// <param name="imageAttachments">Sanitized in-memory images.</param>
    /// <param name="userCaption">Optional caption.</param>
    /// <param name="knownPatientNames">Additional household aliases for scrubbing.</param>
    /// <param name="progressSink">Optional progress callback.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Scrubbed visual observations and extraction candidates.</returns>
    Task<ClinicalVisionIntakeResultDto> AnalyzeUploadedImagesAsync(
        IPatientClinicalScope scope,
        IReadOnlyList<AgentImageAttachment> imageAttachments,
        string? userCaption = null,
        IReadOnlyCollection<string>? knownPatientNames = null,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default);
}
