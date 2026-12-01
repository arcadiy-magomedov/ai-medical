namespace AiMedical.Domain.Training;

/// <summary>
/// Represents a patient's persisted training goal in <c>medical.db.training_goals</c> (all numeric weights use exact <see cref="decimal"/>).
/// </summary>
/// <param name="GoalId">Canonical UUIDv7 goal identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="GoalType">Primary training goal category.</param>
/// <param name="TargetSummary">Concise user-facing goal summary.</param>
/// <param name="TargetWeightKg">Optional target bodyweight in kilograms (<c>(0m, 450m]</c>).</param>
/// <param name="DaysPerWeek">Planned training frequency in days per week (<c>1..7</c>).</param>
/// <param name="SessionMinutes">Target session duration in minutes (<c>15..240</c>).</param>
/// <param name="AvailableEquipment">Normalized equipment slugs available to the patient.</param>
/// <param name="Status">Lifecycle status of the goal.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="UpdatedAtUtc">UTC last-updated timestamp.</param>
public sealed record TrainingGoalDto(
    Guid GoalId,
    Guid PatientId,
    TrainingGoalType GoalType,
    string TargetSummary,
    decimal? TargetWeightKg,
    int DaysPerWeek,
    int SessionMinutes,
    IReadOnlyList<string> AvailableEquipment,
    TrainingGoalStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);
