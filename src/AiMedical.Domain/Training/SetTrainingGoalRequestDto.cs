namespace AiMedical.Domain.Training;

/// <summary>
/// Patient-pinned request contract for setting or updating an active training goal via <see cref="ITrainerPatientScope.SetTrainingGoalAsync"/>.
/// </summary>
/// <param name="GoalType">Primary training goal category.</param>
/// <param name="TargetSummary">Concise goal summary (<c>1..500</c> characters).</param>
/// <param name="TargetWeightKg">Optional target bodyweight in kilograms (<c>(0m, 450m]</c>).</param>
/// <param name="DaysPerWeek">Planned training days per week (<c>1..7</c>).</param>
/// <param name="SessionMinutes">Planned session duration in minutes (<c>15..240</c>).</param>
/// <param name="AvailableEquipment">Normalized available equipment allowlist.</param>
/// <param name="RequestedAtUtc">Optional explicit UTC timestamp supplied by <see cref="TimeProvider"/>.</param>
public sealed record SetTrainingGoalRequestDto(
    TrainingGoalType GoalType,
    string TargetSummary,
    decimal? TargetWeightKg,
    int DaysPerWeek,
    int SessionMinutes,
    IReadOnlyList<string> AvailableEquipment,
    DateTimeOffset? RequestedAtUtc = null);
