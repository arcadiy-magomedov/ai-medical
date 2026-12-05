namespace AiMedical.Domain.Clinical;

/// <summary>
/// Structured subspecialty referral emitted by the primary-care General Physician coordinator (<c>SPEC-14</c>).
/// </summary>
/// <param name="RequestedSpecialtyCode">Canonical lowercase snake_case specialty identifier (for example, <c>diabetologist</c>, <c>nutritionist</c>, <c>personal_trainer</c>, <c>cardiologist</c>, <c>nephrologist</c>, <c>gastroenterologist</c>, <c>dermatologist</c>, <c>hematologist</c>, <c>endocrinologist</c>).</param>
/// <param name="ReferralReasonLocalized">User-facing clinical rationale authored 100% in <c>DetectedLocale</c>.</param>
/// <param name="ClinicalHandoffSummary">PII-scrubbed clinical handoff summary synthesizing labs, anthropometrics, medications, and open questions for the specialist.</param>
/// <param name="CitedProvenanceOrObservationIds">Verified in-turn <c>LabObservationId</c> UUIDs, <c>CalculationProvenanceId</c> values, <c>doc-&lt;uuid&gt;</c> identifiers, or <c>EvidenceChunkId</c> UUIDs justifying the referral.</param>
public sealed record SpecialistReferralDto(
    string RequestedSpecialtyCode,
    string ReferralReasonLocalized,
    string ClinicalHandoffSummary,
    IReadOnlyList<string> CitedProvenanceOrObservationIds);
