namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Deterministic workout schedule adherence metrics in <see cref="decimal"/> precision.
/// </summary>
/// <param name="CompletedSessions">Number of logged workout sessions inside the evaluation window.</param>
/// <param name="PlannedSessions">Expected session count based on target days per week (<c>DaysPerWeek * WindowDays / 7m</c>).</param>
/// <param name="RawAdherencePct">Uncapped adherence percentage (<c>CompletedSessions / PlannedSessions * 100m</c>).</param>
/// <param name="CappedAdherencePct">Adherence percentage clamped to <c>[0m, 100m]</c>.</param>
/// <param name="AdherenceClassification">Schedule consistency classification (<c>LOW_ADHERENCE_CONSOLIDATE_FREQUENCY</c>, <c>MODERATE_ADHERENCE</c>, <c>HIGH_CONSISTENT_ADHERENCE</c>, or <c>UNPLANNED_EXTRA_FREQUENCY</c>).</param>
/// <param name="CalculationProvenanceId">Deterministic SHA-256 calculation provenance identifier.</param>
public sealed record AdherenceMetrics(
    int CompletedSessions,
    decimal PlannedSessions,
    decimal RawAdherencePct,
    decimal CappedAdherencePct,
    string AdherenceClassification,
    string CalculationProvenanceId);
