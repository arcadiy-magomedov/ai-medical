namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Condition-stratified protein, fiber, cardiometabolic saturated-fat, and sodium envelope (<c>SPEC-14</c>).
/// </summary>
/// <param name="PrimaryProteinGuideline">Guideline stratum governing protein prescription (<c>KDIGO-2024-CKD-G3-G5</c>, <c>ISSN-Resistance-Training</c>, <c>GLP1-RA-LeanMass-Preservation</c>, <c>ESPEN-PROT-AGE-OlderAdult</c>, <c>General-Adult-DRI</c>, or <c>Pediatric-DRI</c>).</param>
/// <param name="ProteinDosingWeightKg">Body weight (<c>kg</c>) used for <c>g/kg/day</c> scaling (uses Adjusted Body Weight when adult <c>BMI &gt;= 30 kg/m^2</c>).</param>
/// <param name="UsedAdjustedBodyWeightForObesity">True when Adjusted Body Weight (<c>IBW_BMI25 + 0.25 * (Actual - IBW_BMI25)</c>) was applied for <c>BMI &gt;= 30</c>.</param>
/// <param name="ProteinMinGramsPerKgPerDay">Lower bound of recommended protein intake in <c>g/kg/day</c>.</param>
/// <param name="ProteinMaxGramsPerKgPerDay">Upper bound / KDIGO cap of recommended protein intake in <c>g/kg/day</c>.</param>
/// <param name="ProteinMinGramsPerDay">Lower daily protein target in <c>g/day</c>.</param>
/// <param name="ProteinMaxGramsPerDay">Upper daily protein target in <c>g/day</c>.</param>
/// <param name="ConflictRequiresClinicianReview">True when non-dialysis CKD G3–G5 (<c>eGFR &lt; 60</c>) KDIGO <c>0.8 g/kg/d</c> cap conflicts with high-protein athletic or <c>GLP-1 RA</c> demand.</param>
/// <param name="ConflictCode">Machine-readable conflict code when <paramref name="ConflictRequiresClinicianReview"/> is <see langword="true"/>.</param>
/// <param name="DietaryFiberTargetGramsPerDay">Daily dietary fiber target (<c>14 g / 1,000 kcal</c>).</param>
/// <param name="GradualFiberTitrationWarning">True when active GI/IBS symptoms require slow stepwise fiber and hydration titration.</param>
/// <param name="MaxSaturatedFatPercentKcal">Maximum saturated fat percentage of total kcal (<c>6.0%</c> AHA target when atherogenic lipids are elevated; <c>10.0%</c> otherwise).</param>
/// <param name="MaxSaturatedFatGramsPerDay">Maximum daily saturated fat in <c>g/day</c> (<c>9 kcal/g</c>).</param>
/// <param name="MaxSodiumMgPerDay">Maximum daily sodium intake in <c>mg/day</c> (<c>2,000 mg/day</c> in hypertension/CKD; <c>2,300 mg/day</c> general).</param>
/// <param name="GuidanceNotes">Condition-specific clinical nutrition notes (for example, <c>GLP-1 RA</c> small-meal GI tolerance and hydration).</param>
public sealed record MacronutrientEnvelopeResult(
    string PrimaryProteinGuideline,
    decimal ProteinDosingWeightKg,
    bool UsedAdjustedBodyWeightForObesity,
    decimal ProteinMinGramsPerKgPerDay,
    decimal ProteinMaxGramsPerKgPerDay,
    decimal ProteinMinGramsPerDay,
    decimal ProteinMaxGramsPerDay,
    bool ConflictRequiresClinicianReview,
    string? ConflictCode,
    decimal DietaryFiberTargetGramsPerDay,
    bool GradualFiberTitrationWarning,
    decimal MaxSaturatedFatPercentKcal,
    decimal MaxSaturatedFatGramsPerDay,
    decimal MaxSodiumMgPerDay,
    IReadOnlyList<string> GuidanceNotes);
