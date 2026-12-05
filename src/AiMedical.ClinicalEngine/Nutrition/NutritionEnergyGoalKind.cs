namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Requested caloric balance objective evaluated against pediatric, BMI, pregnancy, malnutrition, and refeeding safety gates (<c>SPEC-14</c>).
/// </summary>
public enum NutritionEnergyGoalKind
{
    /// <summary>
    /// Weight-stable / Z-score-maintaining eucaloric target.
    /// </summary>
    Maintenance = 0,

    /// <summary>
    /// Moderate caloric deficit for adult overweight/adiposity reduction (blocked in pediatrics, underweight, pregnancy/lactation, malnutrition, refeeding risk, or eating disorders).
    /// </summary>
    CaloricDeficitWeightLoss = 1,

    /// <summary>
    /// Controlled hypercaloric surplus for hypertrophy or supervised nutritional repletion.
    /// </summary>
    LeanMassGainSurplus = 2,
}
