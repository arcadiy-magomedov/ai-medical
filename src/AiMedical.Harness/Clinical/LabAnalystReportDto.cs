namespace AiMedical.Harness.Clinical;

/// <summary>
/// Structured MARC Stage 2 quantitative laboratory, longitudinal trend, and pre-analytical interference report.
/// </summary>
/// <param name="AnalyzedObservationIds">UUIDv7 identifiers of laboratory observations analyzed in Stage 2.</param>
/// <param name="CalculationProvenanceIds">Deterministic <c>AiMedical.ClinicalEngine</c> calculation provenance IDs invoked.</param>
/// <param name="InterferenceFindings">Biotin and medication/supplement assay washout findings.</param>
/// <param name="QuantitativeHighlights">Zero-mental-math quantitative summary notes grounded in <c>ClinicalEngine</c> outputs.</param>
/// <param name="CanonicalEvidenceQueries">Additional PHI-free canonical English queries for downstream specialists.</param>
public sealed record LabAnalystReportDto(
    IReadOnlyList<Guid> AnalyzedObservationIds,
    IReadOnlyList<string> CalculationProvenanceIds,
    IReadOnlyList<string> InterferenceFindings,
    IReadOnlyList<string> QuantitativeHighlights,
    IReadOnlyList<string> CanonicalEvidenceQueries);
