namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// KDIGO 2024 composite cardiorenal prognosis risk category combining eGFR (<c>G1..G5</c>) and albuminuria (<c>A1..A3</c>).
/// </summary>
public enum KdigoRiskCategory
{
    /// <summary>
    /// Low composite cardiorenal risk (<c>G1/G2</c> with <c>A1</c>).
    /// </summary>
    LowRisk = 0,

    /// <summary>
    /// Moderately increased risk (<c>G1/G2 + A2</c> or <c>G3a + A1</c>).
    /// </summary>
    ModeratelyIncreasedRisk = 1,

    /// <summary>
    /// High cardiorenal risk (<c>G1/G2 + A3</c>, <c>G3a + A2</c>, or <c>G3b + A1</c>).
    /// </summary>
    HighRisk = 2,

    /// <summary>
    /// Very high cardiorenal risk (<c>G3a + A3</c>, <c>G3b + A2/A3</c>, or any <c>G4/G5</c>).
    /// </summary>
    VeryHighRisk = 3,
}
