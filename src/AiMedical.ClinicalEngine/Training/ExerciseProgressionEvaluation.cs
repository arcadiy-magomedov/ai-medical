using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Deterministic longitudinal progression evaluation for a single <c>(ExerciseCode, IsUnilateral)</c> lift series in <see cref="decimal"/> precision.
/// </summary>
/// <param name="ExerciseCode">Canonical <c>snake_case</c> exercise slug.</param>
/// <param name="ExerciseDisplayName">Display name of the exercise.</param>
/// <param name="MovementPattern">Canonical movement pattern.</param>
/// <param name="IsUnilateral">True when evaluating unilateral exposures.</param>
/// <param name="State">Evaluated <see cref="ExerciseProgressionState"/>.</param>
/// <param name="IsReadyToProgressLoad">True when recent submaximal or progressive exposures support a small next-session load/rep increment without pain or fatigue blocks.</param>
/// <param name="LatestTopSetLoadKg">Top-set external load on the latest exposure (<see cref="decimal"/>).</param>
/// <param name="LatestTopSetReps">Repetitions completed on the latest top set.</param>
/// <param name="LatestBestE1RmKg">Best consensus <c>e1RM</c> on the latest exposure (<see langword="null"/> when <c>Age &lt; 18</c> or <c>Reps &gt; 12</c>).</param>
/// <param name="PreviousBestE1RmKg">Prior best consensus <c>e1RM</c> across earlier exposures.</param>
/// <param name="EstimatedOneRepMaxDeltaKg">Signed <see cref="decimal"/> <c>e1RM</c> change vs prior exposure.</param>
/// <param name="LatestExposureTonnageKg">Total exercise external tonnage on the latest exposure (<see cref="decimal"/>).</param>
/// <param name="MeanWorkingRpe">Mean working-set RPE on the latest exposure (<see cref="decimal"/>).</param>
/// <param name="ExposureCount">Total session exposures analyzed.</param>
/// <param name="StallSpanDays">Elapsed calendar days across stalled exposures when <paramref name="State"/> is <see cref="ExerciseProgressionState.PlateauDetected"/>.</param>
/// <param name="HasActivePainFlag">True when pain was flagged on recent exposures.</param>
/// <param name="GuardCodes">Deterministic progression and safety guard codes.</param>
/// <param name="CalculationProvenanceId">Deterministic SHA-256 calculation provenance identifier.</param>
public sealed record ExerciseProgressionEvaluation(
    string ExerciseCode,
    string ExerciseDisplayName,
    MovementPattern MovementPattern,
    bool IsUnilateral,
    ExerciseProgressionState State,
    bool IsReadyToProgressLoad,
    decimal? LatestTopSetLoadKg,
    int? LatestTopSetReps,
    decimal? LatestBestE1RmKg,
    decimal? PreviousBestE1RmKg,
    decimal? EstimatedOneRepMaxDeltaKg,
    decimal LatestExposureTonnageKg,
    decimal? MeanWorkingRpe,
    int ExposureCount,
    int StallSpanDays,
    bool HasActivePainFlag,
    IReadOnlyList<string> GuardCodes,
    string CalculationProvenanceId)
{
    /// <summary>
    /// Projects this evaluation into the shared <see cref="ExerciseProgressionSummaryDto"/> domain contract.
    /// </summary>
    /// <returns>A populated <see cref="ExerciseProgressionSummaryDto"/>.</returns>
    public ExerciseProgressionSummaryDto ToSummaryDto() =>
        new(
            ExerciseCode: ExerciseCode,
            ExerciseDisplayName: ExerciseDisplayName,
            MovementPattern: MovementPattern,
            IsUnilateral: IsUnilateral,
            ProgressionState: State,
            ExposureCount: ExposureCount,
            LatestExposureTonnageKg: LatestExposureTonnageKg,
            LatestTopSetLoadKg: LatestTopSetLoadKg,
            LatestTopSetReps: LatestTopSetReps,
            LatestEstimatedOneRepMaxKg: LatestBestE1RmKg,
            PreviousEstimatedOneRepMaxKg: PreviousBestE1RmKg,
            EstimatedOneRepMaxDeltaKg: EstimatedOneRepMaxDeltaKg,
            MeanWorkingRpe: MeanWorkingRpe,
            HasActivePainFlag: HasActivePainFlag,
            GuardCodes: GuardCodes);
}
