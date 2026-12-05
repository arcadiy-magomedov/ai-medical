namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Clinical severity tier of a deterministic drug–nutrient interaction (<c>SPEC-14</c>).
/// </summary>
public enum DrugNutrientSeverity
{
    /// <summary>
    /// Periodic laboratory monitoring or general dietary awareness (for example, Metformin and Vitamin B12).
    /// </summary>
    MonitoringAdvisory = 0,

    /// <summary>
    /// Strict administration timing separation or dietary consistency required (for example, Levothyroxine, Alendronate, Warfarin, CYP3A4 statins).
    /// </summary>
    ModerateActionRequired = 1,

    /// <summary>
    /// High-risk electrolyte, bleeding, or hypertensive crisis interaction (for example, ACEi/ARB/MRA + KCl salt substitutes with impaired eGFR/high K+, or MAOI + tyramine).
    /// </summary>
    HighRiskAvoidanceRequired = 2,
}
