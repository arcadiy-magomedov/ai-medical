namespace AiMedical.Domain.Training;

/// <summary>
/// Chronic medical condition constraint relevant to exercise intensity, breathing mechanics, or metabolic safety.
/// </summary>
/// <param name="ConditionCodeOrLabel">Canonical English condition label.</param>
/// <param name="ExercisePrecautionSummary">Required training precaution (for example, avoiding sustained Valsalva maneuver in uncontrolled hypertension).</param>
public sealed record ChronicConditionConstraintDto(
    string ConditionCodeOrLabel,
    string ExercisePrecautionSummary);
