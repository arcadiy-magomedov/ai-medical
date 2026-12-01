namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Curated pediatric weight-based (<c>mg/kg</c>) dosing envelope with mandatory adult maximum single and daily dose ceilings.
/// </summary>
/// <param name="SubstanceKey">Normalized substance slug or RxNorm RxCUI.</param>
/// <param name="CanonicalNameEn">Canonical English generic substance name.</param>
/// <param name="MinMgPerKgPerDose">Minimum recommended single dose in <c>mg/kg</c>.</param>
/// <param name="MaxMgPerKgPerDose">Maximum recommended single dose in <c>mg/kg</c>.</param>
/// <param name="MaxMgPerKgPerDay">Maximum cumulative 24-hour dose in <c>mg/kg/day</c>.</param>
/// <param name="AdultMaxSingleDoseMg">Hard adult single-dose ceiling in <c>mg</c> (<c>Math.Min(weightKg * mgPerKg, AdultMaxSingleDoseMg)</c>).</param>
/// <param name="AdultMaxDailyDoseMg">Hard adult 24-hour cumulative dose ceiling in <c>mg</c>.</param>
/// <param name="MinimumAgeDays">Minimum validated chronological age in days below which this rule is blocked.</param>
/// <param name="MinimumEgfrMlMinPer173M2">Optional renal eGFR floor below which standard interval dosing requires renal adjustment.</param>
/// <param name="Citation">Primary pediatric formulary citation.</param>
public sealed record PediatricDrugRule(
    string SubstanceKey,
    string CanonicalNameEn,
    decimal MinMgPerKgPerDose,
    decimal MaxMgPerKgPerDose,
    decimal MaxMgPerKgPerDay,
    decimal AdultMaxSingleDoseMg,
    decimal AdultMaxDailyDoseMg,
    int MinimumAgeDays,
    decimal? MinimumEgfrMlMinPer173M2,
    string Citation);
