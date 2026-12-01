namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic Homeostatic Model Assessment for Insulin Resistance (<c>HOMA-IR</c>) result in <see cref="decimal"/> precision.
/// </summary>
/// <param name="HomaIr">Computed HOMA-IR index (<c>Glucose_mmol_L * Insulin_uIU_mL / 22.5</c>).</param>
/// <param name="FastingGlucoseMmolPerL">Canonicalized fasting glucose in <c>mmol/L</c>.</param>
/// <param name="FastingInsulinUiuPerMl">Canonicalized fasting insulin in <c>uIU/mL</c>.</param>
/// <param name="ClinicalCaveatCodes">Deterministic caveat flags (for example, pubertal growth-hormone shift or unconfirmed fasting state).</param>
public sealed record HomaIrResult(
    decimal HomaIr,
    decimal FastingGlucoseMmolPerL,
    decimal FastingInsulinUiuPerMl,
    IReadOnlyList<string> ClinicalCaveatCodes);
