namespace AiMedical.Domain.Training;

/// <summary>
/// Active or washout medication/supplement precaution relevant to safe training prescription.
/// </summary>
/// <param name="RegimenId">UUIDv7 regimen identifier.</param>
/// <param name="SubstanceCanonicalNameEn">Canonical English substance name.</param>
/// <param name="WarningCode">Machine-readable warning code (for example, <c>NSAID_NOCICEPTIVE_PAIN_MASKING</c>, <c>FLUOROQUINOLONE_TENDON_RUPTURE_RISK</c>, <c>INSULIN_HYPOGLYCEMIA_RISK</c>, <c>BETA_BLOCKER_BLUNTED_HR</c>).</param>
/// <param name="PrecautionDirective">Mandatory coaching/programming adaptation directive.</param>
public sealed record MedicationExerciseWarningDto(
    Guid RegimenId,
    string SubstanceCanonicalNameEn,
    string WarningCode,
    string PrecautionDirective);
