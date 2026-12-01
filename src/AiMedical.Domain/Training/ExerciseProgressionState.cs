using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Training;

/// <summary>
/// Classifies longitudinal progression status for a canonical <c>(ExerciseCode, IsUnilateral)</c> lift series.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ExerciseProgressionState>))]
[JsonConverter(typeof(JsonStringEnumConverter<ExerciseProgressionState>))]
public enum ExerciseProgressionState
{
    /// <summary>
    /// Fewer than 2 logged exposures available for delta comparison.
    /// </summary>
    [JsonStringEnumMemberName("insufficient_exposures")]
    InsufficientExposures = 0,

    /// <summary>
    /// Positive <c>e1RM</c>, work, or RPE-efficiency progression achieved without pain flags.
    /// </summary>
    [JsonStringEnumMemberName("progressive_overload_achieved")]
    ProgressiveOverloadAchieved = 1,

    /// <summary>
    /// Stable submaximal output within <c>+-2.5%</c>.
    /// </summary>
    [JsonStringEnumMemberName("maintaining")]
    Maintaining = 2,

    /// <summary>
    /// Stalled output across 3 or more exposures near capacity (<c>RPE &gt;= 8.0m</c> or <c>RIR &lt;= 2</c>).
    /// </summary>
    [JsonStringEnumMemberName("plateau_detected")]
    PlateauDetected = 3,

    /// <summary>
    /// Declining output under elevated fatigue warranting volume/intensity backoff.
    /// </summary>
    [JsonStringEnumMemberName("deload_recommended")]
    DeloadRecommended = 4,

    /// <summary>
    /// Active <c>pain_flag == true</c> blocking load/volume increases and requiring biomechanical substitution or unloading.
    /// </summary>
    [JsonStringEnumMemberName("pain_limited_regression")]
    PainLimitedRegression = 5,
}
