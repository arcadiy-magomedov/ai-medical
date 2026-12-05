using AiMedical.Domain.Training;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Read-only projection of a patient's logged Personal Trainer workload and active training goal for safe Clinical Nutritionist energy and protein alignment (<c>SPEC-14</c>).
/// </summary>
/// <param name="LookbackDays">Number of calendar days evaluated (<c>7..90</c>).</param>
/// <param name="ActiveGoalType">Optional active <see cref="TrainingGoalType"/>.</param>
/// <param name="TargetSummary">Optional active training goal summary.</param>
/// <param name="PlannedDaysPerWeek">Optional planned weekly training sessions from active goal.</param>
/// <param name="PlannedSessionMinutes">Optional planned session duration in minutes from active goal.</param>
/// <param name="CompletedSessionCount">Total completed workout sessions logged inside the lookback window.</param>
/// <param name="SessionsPerWeek">Average completed workout sessions per 7-day week across the lookback window.</param>
/// <param name="AverageSessionDurationMinutes">Mean logged session duration in minutes when recorded.</param>
/// <param name="TotalTonnageKg">Exact cumulative resistance tonnage (<c>kg</c>) logged across the lookback window.</param>
/// <param name="LatestSessionAtUtc">Optional UTC timestamp of the most recent logged workout session.</param>
public sealed record NutritionTrainingLoadSummaryDto(
    int LookbackDays,
    TrainingGoalType? ActiveGoalType,
    string? TargetSummary,
    int? PlannedDaysPerWeek,
    int? PlannedSessionMinutes,
    int CompletedSessionCount,
    decimal SessionsPerWeek,
    decimal? AverageSessionDurationMinutes,
    decimal TotalTonnageKg,
    DateTimeOffset? LatestSessionAtUtc)
{
    /// <summary>
    /// Returns an empty training-load projection when no Personal Trainer goals or workout sessions exist.
    /// </summary>
    /// <param name="lookbackDays">Evaluated lookback window in days.</param>
    /// <returns>An empty <see cref="NutritionTrainingLoadSummaryDto"/>.</returns>
    public static NutritionTrainingLoadSummaryDto Empty(int lookbackDays = 28) =>
        new(
            LookbackDays: Math.Clamp(lookbackDays <= 0 ? 28 : lookbackDays, 7, 90),
            ActiveGoalType: null,
            TargetSummary: null,
            PlannedDaysPerWeek: null,
            PlannedSessionMinutes: null,
            CompletedSessionCount: 0,
            SessionsPerWeek: 0m,
            AverageSessionDurationMinutes: null,
            TotalTonnageKg: 0m,
            LatestSessionAtUtc: null);
}
