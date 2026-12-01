namespace AiMedical.Domain.Clinical;

/// <summary>
/// Atomic, citation-bound clinical statement within <see cref="GroundedClinicalAdviceDto"/>, explicitly bound to
/// <see cref="LabObservationIds"/>, <see cref="CalculationProvenanceIds"/>, and/or <see cref="EvidenceChunkIds"/>.
/// </summary>
/// <param name="ClaimId">Canonical UUIDv7 claim identifier referenced by <see cref="ClaimVerificationItemDto"/>.</param>
/// <param name="Section">Target presentation section.</param>
/// <param name="Kind">Epistemic claim category.</param>
/// <param name="Statement">User-facing statement authored 100% in <c>DetectedLocale</c>.</param>
/// <param name="LabObservationIds">Bound <c>medical.db.lab_observations</c> UUIDv7 identifiers.</param>
/// <param name="CalculationProvenanceIds">Bound deterministic <c>AiMedical.ClinicalEngine</c> <c>CalculationProvenanceId</c> values.</param>
/// <param name="EvidenceChunkIds">Bound <see cref="EvidenceChunk"/> UUIDv7 identifiers.</param>
/// <param name="Citations">Optional expanded <see cref="EvidenceCitationDto"/> metadata for footnote formatting.</param>
public sealed record ClinicalClaimDto(
    Guid ClaimId,
    ClinicalAdviceSection Section,
    ClinicalClaimKind Kind,
    string Statement,
    IReadOnlyList<Guid> LabObservationIds,
    IReadOnlyList<string> CalculationProvenanceIds,
    IReadOnlyList<Guid> EvidenceChunkIds,
    IReadOnlyList<EvidenceCitationDto>? Citations = null)
{
    /// <summary>
    /// Gets a value indicating whether the claim binds to at least one verified observation, deterministic calculation, or evidence chunk.
    /// </summary>
    public bool HasGroundingBinding =>
        LabObservationIds.Count > 0
        || CalculationProvenanceIds.Count > 0
        || EvidenceChunkIds.Count > 0;
}
