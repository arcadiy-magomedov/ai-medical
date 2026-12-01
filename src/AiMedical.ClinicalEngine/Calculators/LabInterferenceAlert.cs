using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic pre-analytical medication or supplement assay interference alert (for example, Biotin within 72h/168h prior to immunoassay draw).
/// </summary>
/// <param name="RegimenId">UUIDv7 identifier of the overlapping <c>MedicationRegimenRecord</c>.</param>
/// <param name="SubstanceCanonicalNameEn">Canonical English substance name.</param>
/// <param name="AffectedLoincCode">Laboratory <see cref="LoincCode"/> affected by the interference.</param>
/// <param name="InterferenceCode">Machine-readable interference classification code.</param>
/// <param name="PredictedDirection">Predicted analytical bias direction (for example, <c>falsely_decreased_sandwich_assay</c> or <c>falsely_increased_competitive_assay</c>).</param>
/// <param name="RequiredWashoutHours">Required abstinence/washout duration in hours prior to blood collection (<see cref="decimal"/>).</param>
/// <param name="ElapsedHoursSinceLastExposure">Elapsed hours between last dose/discontinuation and specimen draw when known.</param>
/// <param name="ClinicalRecommendation">Actionable pre-analytical repeat-testing or confirmation guidance.</param>
public sealed record LabInterferenceAlert(
    Guid RegimenId,
    string SubstanceCanonicalNameEn,
    LoincCode AffectedLoincCode,
    string InterferenceCode,
    string PredictedDirection,
    decimal RequiredWashoutHours,
    decimal? ElapsedHoursSinceLastExposure,
    string ClinicalRecommendation);
