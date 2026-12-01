namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic estimated glomerular filtration rate (<c>eGFR</c>) result in <see cref="decimal"/> precision.
/// </summary>
/// <param name="EgfrMlMinPer173M2">Computed eGFR in <c>mL/min/1.73m^2</c> (<see cref="decimal"/>).</param>
/// <param name="EquationUsed">Identifier of the equation applied (<c>CKD-EPI-2021</c> or <c>Bedside-Schwartz-2009</c>).</param>
/// <param name="KdigoGfrCategory">KDIGO GFR stage (<c>G1</c>, <c>G2</c>, <c>G3a</c>, <c>G3b</c>, <c>G4</c>, or <c>G5</c>).</param>
/// <param name="AlternateSexEgfrMlMinPer173M2">Secondary sex-coefficient eGFR when evaluating <c>SexAtBirth.Intersex</c> in adult mode.</param>
/// <param name="ClinicalCaveatCodes">Deterministic caveat flags (for example, Jaffe assay or adolescent transition boundary notes).</param>
public sealed record EgfrCalculationResult(
    decimal EgfrMlMinPer173M2,
    string EquationUsed,
    string KdigoGfrCategory,
    decimal? AlternateSexEgfrMlMinPer173M2,
    IReadOnlyList<string> ClinicalCaveatCodes);
