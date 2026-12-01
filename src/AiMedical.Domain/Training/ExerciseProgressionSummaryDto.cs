namespace AiMedical.Domain.Training;

/// <summary>
/// Deterministic per-exercise progression summary within <see cref="TrainingDiaryAnalysisDto"/> using exact <see cref="decimal"/> arithmetic.
/// </summary>
/// <param name="ExerciseCode">Canonical <c>snake_case</c> exercise slug.</param>
/// <param name="ExerciseDisplayName">Display name for the exercise.</param>
/// <param name="MovementPattern">Canonical movement pattern.</param>
/// <param name="IsUnilateral">Indicates whether progression applies to unilateral sets.</param>
/// <param name="ProgressionState">Deterministic overload, plateau, deload, or pain-limited classification.</param>
/// <param name="ExposureCount">Number of logged session exposures analyzed.</param>
/// <param name="LatestExposureTonnageKg">Total exercise tonnage in the latest session exposure (<see cref="decimal"/>).</param>
/// <param name="LatestTopSetLoadKg">Top-set external load in kilograms on the latest exposure (<see cref="decimal"/>).</param>
/// <param name="LatestTopSetReps">Repetitions completed on the latest top set.</param>
/// <param name="LatestEstimatedOneRepMaxKg">Latest consensus Epley/Brzycki <c>e1RM</c> in kilograms (<see langword="null"/> when <c>Age &lt; 18</c> or <c>Reps &gt; 12</c>).</param>
/// <param name="PreviousEstimatedOneRepMaxKg">Prior best consensus <c>e1RM</c> in kilograms.</param>
/// <param name="EstimatedOneRepMaxDeltaKg">Exact <see cref="decimal"/> change in <c>e1RM</c> vs prior exposure.</param>
/// <param name="MeanWorkingRpe">Mean working-set RPE on the latest exposure (<see cref="decimal"/>).</param>
/// <param name="HasActivePainFlag">Indicates whether pain was flagged in recent exposures.</param>
/// <param name="GuardCodes">Deterministic calculation or domain guard codes (for example, <c>PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN</c>).</param>
public sealed record ExerciseProgressionSummaryDto(
    string ExerciseCode,
    string ExerciseDisplayName,
    MovementPattern MovementPattern,
    bool IsUnilateral,
    ExerciseProgressionState ProgressionState,
    int ExposureCount,
    decimal LatestExposureTonnageKg,
    decimal? LatestTopSetLoadKg,
    int? LatestTopSetReps,
    decimal? LatestEstimatedOneRepMaxKg,
    decimal? PreviousEstimatedOneRepMaxKg,
    decimal? EstimatedOneRepMaxDeltaKg,
    decimal? MeanWorkingRpe,
    bool HasActivePainFlag,
    IReadOnlyList<string> GuardCodes);
