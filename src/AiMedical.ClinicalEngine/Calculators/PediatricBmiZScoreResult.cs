namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic WHO/CDC pediatric BMI-for-age Box-Cox LMS Z-score, percentile, and AAP 95th-percentile ratio in <see cref="decimal"/> precision.
/// </summary>
/// <param name="BmiKgPerM2">Computed BMI in <c>kg/m^2</c> (<see cref="decimal"/>).</param>
/// <param name="ZScore">Age- and sex-specific BMI Z-score (<see cref="decimal"/>), using WHO/CDC modified SD23 linearization beyond <c>|Z| &gt; 3</c>.</param>
/// <param name="Percentile">Corresponding normal-distribution percentile (<c>0.00m..100.00m</c>).</param>
/// <param name="PercentOf95thPercentile">Ratio of patient BMI to the age/sex 95th-percentile BMI (<c>%</c>) per AAP severe obesity guidelines.</param>
/// <param name="CategoryCode">Pediatric growth classification code (<c>UNDERWEIGHT_LT_5TH</c>, <c>HEALTHY_WEIGHT_5TH_TO_85TH</c>, <c>OVERWEIGHT_85TH_TO_95TH</c>, <c>OBESITY_GE_95TH</c>, or <c>SEVERE_OBESITY_GE_120PCT_OF_95TH</c>).</param>
/// <param name="UsedModifiedTailExtrapolation">True when <c>|Z| &gt; 3.0m</c> modified SD23 tail extrapolation was applied.</param>
/// <param name="ClinicalCaveatCodes">Deterministic caveat flags.</param>
public sealed record PediatricBmiZScoreResult(
    decimal BmiKgPerM2,
    decimal ZScore,
    decimal Percentile,
    decimal PercentOf95thPercentile,
    string CategoryCode,
    bool UsedModifiedTailExtrapolation,
    IReadOnlyList<string> ClinicalCaveatCodes);
