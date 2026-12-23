namespace AiMedical.Harness.Clinical;

/// <summary>A dialogue turn either resolves a factual request, asks for missing context, or hands off to management.</summary>
/// <param name="NeedsConsultation">True when a clinical assessment is required before answering.</param>
/// <param name="Reply">A short record-based answer or one clarifying question. Never used on escalation.</param>
/// <param name="SourceIds">Identifiers from the patient context or scoped tools supporting the reply.</param>
/// <param name="PrepareReview">Prepare a private assessment while awaiting a non-urgent clarification.</param>
/// <param name="NewConcern">The patient switched to a different issue rather than continuing the previous history.</param>
public sealed record ClinicalDialogueDecisionDto(
    bool NeedsConsultation, string? Reply, IReadOnlyList<string>? SourceIds, bool PrepareReview = false, bool NewConcern = false);
