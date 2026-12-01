namespace AiMedical.Harness.Clinical;

/// <summary>
/// Structured MARC Stage 1 clinical intake, elicitation, and specialist routing plan.
/// </summary>
/// <param name="RequiresClarificationBeforeAdvice">True when critical symptom context is missing and interactive elicitation should be requested.</param>
/// <param name="ClarifyingQuestionLocalized">Optional localized question to ask via <c>IElicitationBridge</c>.</param>
/// <param name="SuggestedQuestionChoices">Optional localized quick-reply choices.</param>
/// <param name="DetectedUserPremiseOrHypothesis">True when the user stated a diagnostic or self-treatment hypothesis requiring non-sycophantic evaluation.</param>
/// <param name="UserPremiseSummary">Concise scrubbed summary of the user's stated premise.</param>
/// <param name="SelectedSpecialists">Domain specialists selected for Stage 3 parallel consultation.</param>
/// <param name="CanonicalEvidenceQueries">De-identified canonical English medical literature queries for Layer 2 grounding.</param>
public sealed record ClinicalTriagePlanDto(
    bool RequiresClarificationBeforeAdvice,
    string? ClarifyingQuestionLocalized,
    IReadOnlyList<string> SuggestedQuestionChoices,
    bool DetectedUserPremiseOrHypothesis,
    string? UserPremiseSummary,
    IReadOnlyList<ClinicalSpecialistKind> SelectedSpecialists,
    IReadOnlyList<string> CanonicalEvidenceQueries);
