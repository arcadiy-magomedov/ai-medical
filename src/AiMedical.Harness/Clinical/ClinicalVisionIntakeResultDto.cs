namespace AiMedical.Harness.Clinical;

/// <summary>
/// Structured output of multimodal <c>ClinicalVisionIntake</c> over sanitized image attachments.
/// </summary>
/// <param name="ImageKind">Classified category of the visual attachment.</param>
/// <param name="VisualObservationSummary">Objective, PII-free clinical description of visible dermatologic/anatomical features or document content (never biometric identity recognition).</param>
/// <param name="HasVisibleUrgentWarningSign">True when the image shows visual red flags (for example, lip/tongue angioedema, mucosal blistering/sloughing, purpura, or severe periorbital swelling).</param>
/// <param name="DetectedLanguageTag">Detected BCP-47 language tag when printed text is present (<c>en-US</c>, <c>ru-RU</c>, or <c>cs-CZ</c>).</param>
/// <param name="ExtractedHeaderName">Optional patient name printed on a photographed/scanned medical document.</param>
/// <param name="ExtractedHeaderDateOfBirthIso">Optional patient date of birth printed on a photographed/scanned medical document.</param>
/// <param name="SourceFacilityName">Optional clinic or laboratory name printed on the document.</param>
/// <param name="SpecimenOrExamDateIso">Optional specimen collection or exam date printed on the document.</param>
/// <param name="TableReadings">Verbatim laboratory or vital readings visible in a document or device readout.</param>
/// <param name="ProseFacts">Structured diagnoses, medications, imaging conclusions, or follow-up directives visible in a document.</param>
public sealed record ClinicalVisionIntakeResultDto(
    ClinicalVisionImageKind ImageKind,
    string VisualObservationSummary,
    bool HasVisibleUrgentWarningSign,
    string? DetectedLanguageTag = null,
    string? ExtractedHeaderName = null,
    string? ExtractedHeaderDateOfBirthIso = null,
    string? SourceFacilityName = null,
    string? SpecimenOrExamDateIso = null,
    IReadOnlyList<VisionExtractedReadingDto>? TableReadings = null,
    IReadOnlyList<VisionExtractedFactDto>? ProseFacts = null);
