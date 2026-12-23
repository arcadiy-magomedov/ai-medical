using AiMedical.Domain.Clinical;
using AiMedical.Domain.Standardization;

namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Input contract for deterministic drug–nutrient interaction evaluation across active medication regimens and v2 medication plans (<c>SPEC-14</c>).
/// </summary>
/// <param name="ActiveRegimens">Active <see cref="MedicationRegimenRecord"/> entries from <c>medications_and_supplements</c>.</param>
/// <param name="ActiveMedicationPlans">Active <see cref="MedicationPlanRecord"/> courses from <c>medication_plans</c>.</param>
/// <param name="AdditionalMedicationNames">Optional explicit medication names provided during the current turn.</param>
/// <param name="LatestSerumPotassiumMmolL">Optional latest serum potassium (<c>mmol/L</c>) cross-checked against RAAS/MRA salt-substitute risk.</param>
/// <param name="LatestEgfrMlMinPer173M2">Optional latest eGFR (<c>mL/min/1.73m^2</c>) cross-checked against RAAS/MRA hyperkalemia risk.</param>
/// <param name="AsOfUtc">Evaluation instant for courses with known start and stop times.</param>
public sealed record DrugNutrientEvaluationInput(
    IReadOnlyList<MedicationRegimenRecord>? ActiveRegimens = null,
    IReadOnlyList<MedicationPlanRecord>? ActiveMedicationPlans = null,
    IReadOnlyList<string>? AdditionalMedicationNames = null,
    decimal? LatestSerumPotassiumMmolL = null,
    decimal? LatestEgfrMlMinPer173M2 = null,
    DateTimeOffset? AsOfUtc = null);
