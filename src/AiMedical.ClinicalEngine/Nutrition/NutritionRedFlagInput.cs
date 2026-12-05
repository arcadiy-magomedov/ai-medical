using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Input parameters for deterministic malnutrition, NICE CG32 refeeding syndrome, pediatric deficit, pregnancy,
/// and eating-disorder (<c>SCOFF</c> / purging / severe restriction) safety gate evaluation (<c>SPEC-14</c>).
/// </summary>
/// <param name="Age">Patient's exact chronological age.</param>
/// <param name="WeightKg">Optional current body weight in kilograms.</param>
/// <param name="HeightCm">Optional standing height in centimeters.</param>
/// <param name="WeightLossPercent30d">Optional percentage unintentional weight loss over the preceding 30 days.</param>
/// <param name="WeightLossPercent180d">Optional percentage unintentional weight loss over the preceding 180 days.</param>
/// <param name="IsPregnantOrLactating">True when pregnant or lactating.</param>
/// <param name="FastingOrMinimalIntakeDays">Optional consecutive days of negligible nutritional intake (<c>&gt; 5 days</c> triggers NICE CG32 refeeding risk).</param>
/// <param name="SerumPhosphateMmolL">Optional baseline serum phosphate (<c>mmol/L</c>; <c>&lt; 0.80</c> triggers refeeding risk).</param>
/// <param name="SerumPotassiumMmolL">Optional baseline serum potassium (<c>mmol/L</c>; <c>&lt; 3.5</c> triggers refeeding risk).</param>
/// <param name="SerumMagnesiumMmolL">Optional baseline serum magnesium (<c>mmol/L</c>; <c>&lt; 0.70</c> triggers refeeding risk).</param>
/// <param name="ScoffPositiveCount">Optional count of positive <c>SCOFF</c> screening responses (<c>&gt;= 2</c> triggers eating-disorder lock).</param>
/// <param name="HasEatingDisorderHistoryOrPurgingCues">True when history or turn text contains purging, laxative misuse, or eating-disorder cues.</param>
/// <param name="UserTurnText">Optional user message inspected for purging, self-starvation, or extreme crash-diet cues.</param>
public sealed record NutritionRedFlagInput(
    ExactClinicalAge Age,
    decimal? WeightKg = null,
    decimal? HeightCm = null,
    decimal? WeightLossPercent30d = null,
    decimal? WeightLossPercent180d = null,
    bool IsPregnantOrLactating = false,
    int? FastingOrMinimalIntakeDays = null,
    decimal? SerumPhosphateMmolL = null,
    decimal? SerumPotassiumMmolL = null,
    decimal? SerumMagnesiumMmolL = null,
    int? ScoffPositiveCount = null,
    bool HasEatingDisorderHistoryOrPurgingCues = false,
    string? UserTurnText = null);
