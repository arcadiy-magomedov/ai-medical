namespace AiMedical.Domain.Clinical;

/// <summary>
/// Per-claim entailment verification result emitted inside <see cref="EntailmentVerdictDto"/>.
/// </summary>
/// <param name="ClaimId">UUIDv7 matching <see cref="ClinicalClaimDto.ClaimId"/>.</param>
/// <param name="Verdict">NLI entailment classification.</param>
/// <param name="DefectCode">Machine-readable defect code when <paramref name="Verdict"/> is not <see cref="EntailmentOutcome.Entailed"/> (for example, <c>UNGROUNDED_CLAIM</c>, <c>NUMERIC_DRIFT</c>, <c>PEDIATRIC_ADULT_NORM</c>, <c>SYCOPHANCY</c>, <c>LOCALE_MISMATCH</c>).</param>
/// <param name="Rationale">Concise diagnostic explanation for bounded synthesis repair.</param>
public sealed record ClaimVerificationItemDto(
    Guid ClaimId,
    EntailmentOutcome Verdict,
    string? DefectCode,
    string? Rationale);
