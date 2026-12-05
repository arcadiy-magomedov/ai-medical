namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Deterministic drug–nutrient interaction evaluation result (<c>SPEC-14</c>).
/// </summary>
/// <param name="Interactions">Detected drug–nutrient interaction alerts.</param>
/// <param name="HasHighRiskInteraction">True when at least one <see cref="DrugNutrientSeverity.HighRiskAvoidanceRequired"/> interaction is active.</param>
/// <param name="EvaluatedMedicationCount">Total distinct active medications evaluated.</param>
public sealed record DrugNutrientEvaluationResult(
    IReadOnlyList<DrugNutrientInteractionAlert> Interactions,
    bool HasHighRiskInteraction,
    int EvaluatedMedicationCount);
