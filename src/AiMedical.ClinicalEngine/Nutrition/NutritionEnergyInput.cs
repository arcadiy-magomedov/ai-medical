using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Deterministic input contract for resting and total energy expenditure calculation (<c>SPEC-14</c>).
/// </summary>
/// <param name="Age">Patient's exact chronological age.</param>
/// <param name="SexAtBirth">Biological sex recorded at birth.</param>
/// <param name="WeightKg">Body weight in kilograms (<c>2..450 kg</c>).</param>
/// <param name="HeightCm">Standing height/length in centimeters (<c>40..260 cm</c>).</param>
/// <param name="PalCategory">Standardized PAL category (<c>1.2..1.9</c>).</param>
/// <param name="PalIncludesStructuredTraining">True when <paramref name="PalCategory"/> already accounts for logged structured workouts (preventing double-counting).</param>
/// <param name="RequestedGoal">Requested caloric balance objective.</param>
/// <param name="LeanBodyMassKg">Optional fat-free mass (<c>kg</c>) enabling adult Cunningham equation.</param>
/// <param name="CustomPalMultiplier">Optional explicit PAL override (<c>1.10..2.40</c>).</param>
/// <param name="LoggedStructuredTrainingKcalPerDay">Optional amortized daily structured workout energy expenditure (<c>kcal/day</c>), added only when <paramref name="PalIncludesStructuredTraining"/> is <see langword="false"/>.</param>
/// <param name="IsPregnantOrLactating">True when pregnant or lactating (blocks caloric deficit).</param>
/// <param name="HasMalnutritionRefeedingOrEatingDisorderFlag">True when <see cref="NutritionRedFlagAssessment"/> detected malnutrition, refeeding risk, or eating-disorder cues.</param>
public sealed record NutritionEnergyInput(
    ExactClinicalAge Age,
    SexAtBirth SexAtBirth,
    decimal WeightKg,
    decimal HeightCm,
    PhysicalActivityLevel PalCategory = PhysicalActivityLevel.Sedentary,
    bool PalIncludesStructuredTraining = true,
    NutritionEnergyGoalKind RequestedGoal = NutritionEnergyGoalKind.Maintenance,
    decimal? LeanBodyMassKg = null,
    decimal? CustomPalMultiplier = null,
    decimal? LoggedStructuredTrainingKcalPerDay = null,
    bool IsPregnantOrLactating = false,
    bool HasMalnutritionRefeedingOrEatingDisorderFlag = false);
