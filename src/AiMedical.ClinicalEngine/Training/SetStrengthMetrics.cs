namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Deterministic strength and external tonnage metrics for a single performed workout set in <see cref="decimal"/> precision.
/// </summary>
/// <param name="WorkoutSetId">Identifier of the evaluated workout set.</param>
/// <param name="TonnageKg">Exact set external tonnage (<c>Reps * LoadKg</c>; <c>0m</c> when unweighted bodyweight or zero reps).</param>
/// <param name="EpleyE1RmKg">Epley estimated 1RM (<c>load * (1 + reps/30m)</c>, exact <c>load</c> at <c>reps == 1</c>) for valid adult <c>1..12</c>-rep external-load sets; otherwise <see langword="null"/>.</param>
/// <param name="BrzyckiE1RmKg">Brzycki estimated 1RM (<c>load * 36m / (37m - reps)</c>) for valid adult <c>1..12</c>-rep external-load sets; otherwise <see langword="null"/>.</param>
/// <param name="ConsensusE1RmKg">Mean of Epley and Brzycki <c>e1RM</c> for valid adult <c>1..12</c>-rep sets; otherwise <see langword="null"/>.</param>
/// <param name="HighRepTopSetWorkKgReps">Raw external work metric (<c>Reps * LoadKg</c> in <c>kg*reps</c>) populated when <c>Reps &gt; 12</c> or pediatric <c>e1RM</c> suppression applies.</param>
/// <param name="DomainGuardCode">Machine-readable guard code explaining why <c>e1RM</c> was suppressed (for example, <c>E1RM_REP_DOMAIN_EXCEEDED_OVER_12_REPS</c> or <c>PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN</c>).</param>
/// <param name="CalculationProvenanceId">Deterministic SHA-256 calculation provenance identifier.</param>
public sealed record SetStrengthMetrics(
    string WorkoutSetId,
    decimal TonnageKg,
    decimal? EpleyE1RmKg,
    decimal? BrzyckiE1RmKg,
    decimal? ConsensusE1RmKg,
    decimal? HighRepTopSetWorkKgReps,
    string? DomainGuardCode,
    string CalculationProvenanceId);
