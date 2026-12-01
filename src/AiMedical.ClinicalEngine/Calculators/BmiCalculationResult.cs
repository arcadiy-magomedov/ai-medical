namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic body mass index (<c>BMI</c>) and optional waist-to-height ratio result in <see cref="decimal"/> precision.
/// </summary>
/// <param name="BmiKgPerM2">Computed BMI in <c>kg/m^2</c> (<see cref="decimal"/>).</param>
/// <param name="CategoryCode">WHO adult BMI category or pediatric age/sex-percentile deferral code.</param>
/// <param name="WaistToHeightRatio">Optional central adiposity ratio (<c>waist_cm / height_cm</c>) when waist circumference is provided.</param>
/// <param name="ClinicalCaveatCodes">Deterministic caveat flags.</param>
public sealed record BmiCalculationResult(
    decimal BmiKgPerM2,
    string CategoryCode,
    decimal? WaistToHeightRatio,
    IReadOnlyList<string> ClinicalCaveatCodes);
