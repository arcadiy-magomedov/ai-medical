using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Training;

/// <summary>
/// Classifies the clinical acuity of an orthopedic injury or musculoskeletal restriction in <see cref="ReadOnlyMedicalTrainingProfileDto"/>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<InjuryAcuity>))]
[JsonConverter(typeof(JsonStringEnumConverter<InjuryAcuity>))]
public enum InjuryAcuity
{
    /// <summary>
    /// Acute active strain, sprain, flare, or recent injury requiring strict unloading of affected vectors.
    /// </summary>
    [JsonStringEnumMemberName("acute")]
    Acute = 0,

    /// <summary>
    /// Subacute healing phase requiring modified range-of-motion, tempo, or load limits.
    /// </summary>
    [JsonStringEnumMemberName("subacute")]
    Subacute = 1,

    /// <summary>
    /// Chronic tendinopathy, joint condition, or ongoing rehabilitation constraint.
    /// </summary>
    [JsonStringEnumMemberName("chronic_rehab")]
    ChronicRehab = 2,

    /// <summary>
    /// Resolved historical injury monitored for pain-flag recurrence.
    /// </summary>
    [JsonStringEnumMemberName("resolved_history")]
    ResolvedHistory = 3,
}
