using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.ReferenceRanges;

/// <summary>
/// Deterministic result of evaluating a laboratory observation against lab-printed intervals, age/sex-stratified CALIPER/adult catalogs, and critical panic bounds.
/// </summary>
/// <param name="Classification">Evaluated <see cref="LabAbnormalityClassification"/> (<c>N</c>, <c>L</c>, <c>LL</c>, <c>H</c>, <c>HH</c>, <c>A</c>, or <c>INDETERMINATE</c>).</param>
/// <param name="RangeSource">Provenance of the effective reference interval.</param>
/// <param name="CanonicalValue">Measurement converted to canonical <see cref="UcumUnit"/> when quantitative.</param>
/// <param name="CanonicalUnit">Resolved canonical <see cref="UcumUnit"/>.</param>
/// <param name="EffectiveReferenceLow">Applied lower reference limit in <paramref name="CanonicalUnit"/>.</param>
/// <param name="EffectiveReferenceHigh">Applied upper reference limit in <paramref name="CanonicalUnit"/>.</param>
/// <param name="CuratedFallbackLow">Curated age/sex-stratified lower limit for audit/pediatric cross-checking.</param>
/// <param name="CuratedFallbackHigh">Curated age/sex-stratified upper limit for audit/pediatric cross-checking.</param>
/// <param name="IsCriticalPanic">True when critical panic thresholds (<c>LL</c> / <c>HH</c>) were triggered.</param>
/// <param name="PanicCode">Machine-readable critical panic code when triggered.</param>
/// <param name="WarningCodes">Deterministic guard/warning codes (for example, <c>SUSPECTED_ADULT_REFERENCE_RANGE_ON_PEDIATRIC_SPECIMEN</c> or <c>SEX_SPECIFIC_RANGE_AMBIGUOUS</c>).</param>
public sealed record ReferenceIntervalEvaluationResult(
    LabAbnormalityClassification Classification,
    ReferenceRangeSource RangeSource,
    decimal? CanonicalValue,
    UcumUnit? CanonicalUnit,
    decimal? EffectiveReferenceLow,
    decimal? EffectiveReferenceHigh,
    decimal? CuratedFallbackLow,
    decimal? CuratedFallbackHigh,
    bool IsCriticalPanic,
    string? PanicCode,
    IReadOnlyList<string> WarningCodes);
