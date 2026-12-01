namespace AiMedical.Harness.Clinical;

/// <summary>
/// Structured MARC Stage 3 consultation opinion emitted by an isolated domain specialist.
/// </summary>
/// <param name="Specialist">Domain specialist identifier.</param>
/// <param name="DifferentialAndPhysiologyNotes">Evidence-grounded physiological and differential considerations.</param>
/// <param name="PremiseChallengeNotes">Objective notes addressing or refuting contradicted user hypotheses.</param>
/// <param name="CitedObservationIds">In-turn laboratory observation UUIDv7 identifiers referenced.</param>
/// <param name="CalculationProvenanceIds">In-turn deterministic calculation provenance IDs referenced.</param>
/// <param name="CitedEvidenceChunkIds">In-turn <c>EvidenceChunk</c> UUIDv7 identifiers referenced.</param>
/// <param name="ClinicianFollowUpQuestions">Prioritized questions or confirmatory tests to discuss with a physician.</param>
public sealed record SpecialistOpinionDto(
    ClinicalSpecialistKind Specialist,
    IReadOnlyList<string> DifferentialAndPhysiologyNotes,
    IReadOnlyList<string> PremiseChallengeNotes,
    IReadOnlyList<Guid> CitedObservationIds,
    IReadOnlyList<string> CalculationProvenanceIds,
    IReadOnlyList<Guid> CitedEvidenceChunkIds,
    IReadOnlyList<string> ClinicianFollowUpQuestions);
