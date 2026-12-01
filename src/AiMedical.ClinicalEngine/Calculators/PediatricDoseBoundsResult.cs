namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic pediatric weight-based (<c>mg/kg</c>) single and daily dose safety bounds strictly capped at adult maximum ceilings.
/// </summary>
/// <param name="SubstanceCanonicalNameEn">Canonical English substance name.</param>
/// <param name="WeightKg">Verified patient weight in kilograms (<see cref="decimal"/>).</param>
/// <param name="SingleDoseMinMg">Lower single-dose bound in <c>mg</c>, capped at <c>AdultMaxSingleDoseMg</c>.</param>
/// <param name="SingleDoseMaxMg">Upper single-dose bound in <c>mg</c>, capped at <c>AdultMaxSingleDoseMg</c>.</param>
/// <param name="DailyDoseMaxMg">Upper 24-hour cumulative bound in <c>mg/day</c>, capped at <c>AdultMaxDailyDoseMg</c>.</param>
/// <param name="SingleDoseVolumeMinMl">Optional liquid volume lower bound in <c>mL</c> when concentration (<c>mg/mL</c>) is supplied.</param>
/// <param name="SingleDoseVolumeMaxMl">Optional liquid volume upper bound in <c>mL</c> when concentration (<c>mg/mL</c>) is supplied.</param>
/// <param name="WasCappedAtAdultCeiling">True when raw <c>weightKg * mgPerKg</c> exceeded the adult single or daily maximum ceiling and was clamped.</param>
/// <param name="ClinicalCaveatCodes">Deterministic renal/age safety caveat codes.</param>
public sealed record PediatricDoseBoundsResult(
    string SubstanceCanonicalNameEn,
    decimal WeightKg,
    decimal SingleDoseMinMg,
    decimal SingleDoseMaxMg,
    decimal DailyDoseMaxMg,
    decimal? SingleDoseVolumeMinMl,
    decimal? SingleDoseVolumeMaxMl,
    bool WasCappedAtAdultCeiling,
    IReadOnlyList<string> ClinicalCaveatCodes);
