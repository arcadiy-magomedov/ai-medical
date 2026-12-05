namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Deterministic outcome of malnutrition, NICE CG32 refeeding syndrome, pediatric deficit, pregnancy,
/// and eating-disorder safety screening (<c>SPEC-14</c>).
/// </summary>
/// <param name="AutonomousCaloricDeficitBlocked">True when autonomous weight-loss caloric deficits must be blocked.</param>
/// <param name="IsMalnutritionFlagTriggered">True when underweight (<c>BMI &lt; 18.5</c>) or clinically significant rapid weight loss (<c>&gt; 5% / 30d</c> or <c>&gt; 10% / 180d</c>) is present.</param>
/// <param name="IsRefeedingSyndromeRisk">True when NICE CG32 refeeding syndrome risk criteria (<c>PO4/K+/Mg</c> depletion, prolonged fasting <c>&gt; 5d</c>, <c>BMI &lt; 16</c>, or <c>&gt; 15%</c> loss) are met.</param>
/// <param name="IsEatingDisorderSafetyLockTriggered">True when <c>SCOFF</c>, purging, or extreme restriction cues trigger the eating-disorder safety lock.</param>
/// <param name="EvaluatedBmiKgPerM2">Evaluated BMI in <c>kg/m^2</c> when weight and height were supplied.</param>
/// <param name="TriggerCodes">Machine-readable red-flag codes triggered.</param>
public sealed record NutritionRedFlagAssessment(
    bool AutonomousCaloricDeficitBlocked,
    bool IsMalnutritionFlagTriggered,
    bool IsRefeedingSyndromeRisk,
    bool IsEatingDisorderSafetyLockTriggered,
    decimal? EvaluatedBmiKgPerM2,
    IReadOnlyList<string> TriggerCodes);
