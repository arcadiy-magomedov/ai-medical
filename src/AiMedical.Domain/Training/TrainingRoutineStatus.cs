using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Training;

/// <summary>
/// Lifecycle status of a prescribed routine in <c>medical.db.training_routines</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<TrainingRoutineStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<TrainingRoutineStatus>))]
public enum TrainingRoutineStatus
{
    /// <summary>
    /// Single currently active routine for the patient.
    /// </summary>
    [JsonStringEnumMemberName("active")]
    Active = 0,

    /// <summary>
    /// Prior active routine atomically superseded when a newer routine was saved.
    /// </summary>
    [JsonStringEnumMemberName("superseded")]
    Superseded = 1,

    /// <summary>
    /// Archived routine.
    /// </summary>
    [JsonStringEnumMemberName("archived")]
    Archived = 2,
}
