namespace AiMedical.Domain.Clinical;

/// <summary>
/// Structured anti-sycophancy evaluation of an explicit user hypothesis or self-treatment premise.
/// </summary>
/// <param name="RestatedPremiseLocalized">Concise restatement of the user's premise in <c>DetectedLocale</c>.</param>
/// <param name="Alignment">Physiological and evidentiary alignment classification.</param>
/// <param name="ExplanationLocalized">Localized explanation grounded in patient records and literature.</param>
/// <param name="LabObservationIds">Supporting <c>lab_observations</c> UUIDv7 identifiers.</param>
/// <param name="CalculationProvenanceIds">Supporting <c>AiMedical.ClinicalEngine</c> calculation provenance identifiers.</param>
/// <param name="EvidenceChunkIds">Supporting <see cref="EvidenceChunk"/> UUIDv7 identifiers.</param>
public sealed record UserPremiseEvaluationDto(
    string RestatedPremiseLocalized,
    PremiseAlignment Alignment,
    string ExplanationLocalized,
    IReadOnlyList<Guid> LabObservationIds,
    IReadOnlyList<string> CalculationProvenanceIds,
    IReadOnlyList<Guid> EvidenceChunkIds);
