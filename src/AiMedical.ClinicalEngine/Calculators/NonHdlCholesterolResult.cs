namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic Non-HDL Cholesterol calculation result in <see cref="decimal"/> precision.
/// </summary>
/// <param name="NonHdlCholesterolMmolPerL">Computed Non-HDL-C in <c>mmol/L</c>.</param>
/// <param name="NonHdlCholesterolMgPerDl">Computed Non-HDL-C in <c>mg/dL</c>.</param>
/// <param name="RiskClassificationCode">Age-stratified NHLBI pediatric (<c>&lt; 18y</c>) or adult atherogenic classification code.</param>
/// <param name="ClinicalCaveatCodes">Deterministic caveat flags.</param>
public sealed record NonHdlCholesterolResult(
    decimal NonHdlCholesterolMmolPerL,
    decimal NonHdlCholesterolMgPerDl,
    string RiskClassificationCode,
    IReadOnlyList<string> ClinicalCaveatCodes);
