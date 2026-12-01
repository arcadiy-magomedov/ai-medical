using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Training;

/// <summary>
/// Canonical Personal Trainer goal categories persisted in <c>medical.db.training_goals.goal_type</c> (ADR-009 &amp; ADR-010).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<TrainingGoalType>))]
[JsonConverter(typeof(JsonStringEnumConverter<TrainingGoalType>))]
public enum TrainingGoalType
{
    /// <summary>
    /// Skeletal muscle hypertrophy focus (<c>hypertrophy</c>).
    /// </summary>
    [JsonStringEnumMemberName("hypertrophy")]
    Hypertrophy = 0,

    /// <summary>
    /// Lean mass / weight gain paired with hypertrophy (<c>weight_gain_hypertrophy</c>).
    /// </summary>
    [JsonStringEnumMemberName("weight_gain_hypertrophy")]
    WeightGainHypertrophy = 1,

    /// <summary>
    /// Submaximal or maximal strength development (<c>strength</c>; submaximal <c>8..15</c> reps enforced when <c>Age &lt; 18</c>).
    /// </summary>
    [JsonStringEnumMemberName("strength")]
    Strength = 2,

    /// <summary>
    /// Adipose reduction while preserving lean mass (<c>fat_loss</c>; growth-safe guardrails enforced when <c>Age &lt; 18</c>).
    /// </summary>
    [JsonStringEnumMemberName("fat_loss")]
    FatLoss = 3,

    /// <summary>
    /// Body recomposition at stable bodyweight (<c>body_recomposition</c>).
    /// </summary>
    [JsonStringEnumMemberName("body_recomposition")]
    BodyRecomposition = 4,

    /// <summary>
    /// Cardiorespiratory and muscular endurance (<c>endurance</c>).
    /// </summary>
    [JsonStringEnumMemberName("endurance")]
    Endurance = 5,

    /// <summary>
    /// Symptom-guided mobility, joint stability, and post-injury return-to-activity conditioning (<c>rehab_mobility</c>).
    /// </summary>
    [JsonStringEnumMemberName("rehab_mobility")]
    RehabMobility = 6,

    /// <summary>
    /// Balanced general physical preparedness and health maintenance (<c>general_fitness</c>).
    /// </summary>
    [JsonStringEnumMemberName("general_fitness")]
    GeneralFitness = 7,
}
