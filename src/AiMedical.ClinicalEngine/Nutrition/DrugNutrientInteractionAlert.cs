namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Single deterministic drug–nutrient interaction alert matched against an active medication course (<c>SPEC-14</c>).
/// </summary>
/// <param name="RuleCode">Machine-readable interaction identifier.</param>
/// <param name="MatchedMedicationName">Medication name matched from the patient's active regimen or plan.</param>
/// <param name="Severity">Interaction severity tier.</param>
/// <param name="NutrientOrFoodTarget">Specific food, beverage, mineral, or vitamin involved.</param>
/// <param name="ClinicalGuidance">Actionable non-prescribing nutrition and timing instruction (never altering medication dose).</param>
public sealed record DrugNutrientInteractionAlert(
    string RuleCode,
    string MatchedMedicationName,
    DrugNutrientSeverity Severity,
    string NutrientOrFoodTarget,
    string ClinicalGuidance);
