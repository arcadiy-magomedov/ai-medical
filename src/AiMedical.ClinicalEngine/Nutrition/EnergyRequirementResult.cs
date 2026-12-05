namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Deterministic Resting Energy Expenditure (<c>REE</c>), Total Energy Expenditure (<c>TEE</c>), and safety-gated target energy result (<c>SPEC-14</c>).
/// </summary>
/// <param name="EquationUsed">Primary resting energy equation used (<c>Mifflin-St-Jeor-1990</c>, <c>Cunningham-1980</c>, or <c>Schofield-1985-Pediatric</c>).</param>
/// <param name="RestingEnergyExpenditureKcal">Computed primary <c>REE</c> in <c>kcal/day</c>.</param>
/// <param name="MifflinStJeorReeKcal">Adult Mifflin–St Jeor <c>REE</c> in <c>kcal/day</c> (<see langword="null"/> in pediatrics).</param>
/// <param name="CunninghamReeKcal">Adult Cunningham <c>REE</c> (<c>500 + 22 * LBM</c>) when lean body mass was supplied.</param>
/// <param name="AppliedPalMultiplier">Applied PAL multiplier.</param>
/// <param name="AddedStructuredTrainingKcalPerDay">Structured training <c>kcal/day</c> added on top of <c>REE * PAL</c> (<c>0</c> when <c>PalIncludesStructuredTraining</c> is true).</param>
/// <param name="TotalEnergyExpenditureKcal">Computed eucaloric <c>TEE</c> in <c>kcal/day</c>.</param>
/// <param name="RecommendedTargetKcalPerDay">Safety-gated recommended daily energy target in <c>kcal/day</c>.</param>
/// <param name="EvaluatedBmiKgPerM2">Evaluated BMI in <c>kg/m^2</c>.</param>
/// <param name="CaloricDeficitBlocked">True when a requested caloric deficit was blocked by pediatric, underweight, pregnancy, malnutrition, refeeding, or eating-disorder safety rules.</param>
/// <param name="BlockReasonCode">Machine-readable safety block code when <paramref name="CaloricDeficitBlocked"/> is <see langword="true"/>.</param>
/// <param name="Caveats">Structured calculation and anti-double-counting caveats.</param>
public sealed record EnergyRequirementResult(
    string EquationUsed,
    decimal RestingEnergyExpenditureKcal,
    decimal? MifflinStJeorReeKcal,
    decimal? CunninghamReeKcal,
    decimal AppliedPalMultiplier,
    decimal AddedStructuredTrainingKcalPerDay,
    decimal TotalEnergyExpenditureKcal,
    decimal RecommendedTargetKcalPerDay,
    decimal EvaluatedBmiKgPerM2,
    bool CaloricDeficitBlocked,
    string? BlockReasonCode,
    IReadOnlyList<string> Caveats);
