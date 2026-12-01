using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Training;

/// <summary>
/// Lifecycle status of a <c>medical.db.training_goals</c> row.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<TrainingGoalStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<TrainingGoalStatus>))]
public enum TrainingGoalStatus
{
    /// <summary>
    /// Currently active goal guiding routine prescriptions.
    /// </summary>
    [JsonStringEnumMemberName("active")]
    Active = 0,

    /// <summary>
    /// Completed / achieved goal retained in history.
    /// </summary>
    [JsonStringEnumMemberName("achieved")]
    Achieved = 1,

    /// <summary>
    /// Replaced or archived goal.
    /// </summary>
    [JsonStringEnumMemberName("archived")]
    Archived = 2,
}
