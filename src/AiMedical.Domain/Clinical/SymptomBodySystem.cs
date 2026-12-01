using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Classifies the primary organ/physiological system of a logged symptom episode.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SymptomBodySystem>))]
[JsonConverter(typeof(JsonStringEnumConverter<SymptomBodySystem>))]
public enum SymptomBodySystem
{
    /// <summary>
    /// Gastrointestinal / hepatobiliary system.
    /// </summary>
    [JsonStringEnumMemberName("gastrointestinal")]
    Gastrointestinal = 0,

    /// <summary>
    /// Dermatologic / mucocutaneous system.
    /// </summary>
    [JsonStringEnumMemberName("dermatologic")]
    Dermatologic = 1,

    /// <summary>
    /// Central or peripheral neurologic system.
    /// </summary>
    [JsonStringEnumMemberName("neurologic")]
    Neurologic = 2,

    /// <summary>
    /// Pulmonary / respiratory system.
    /// </summary>
    [JsonStringEnumMemberName("respiratory")]
    Respiratory = 3,

    /// <summary>
    /// Cardiovascular system.
    /// </summary>
    [JsonStringEnumMemberName("cardiovascular")]
    Cardiovascular = 4,

    /// <summary>
    /// Musculoskeletal / orthopedic system.
    /// </summary>
    [JsonStringEnumMemberName("musculoskeletal")]
    Musculoskeletal = 5,

    /// <summary>
    /// Systemic / constitutional symptoms (fever, fatigue, weight change).
    /// </summary>
    [JsonStringEnumMemberName("constitutional")]
    Constitutional = 6,

    /// <summary>
    /// Endocrine / metabolic system.
    /// </summary>
    [JsonStringEnumMemberName("endocrine_metabolic")]
    EndocrineMetabolic = 7,

    /// <summary>
    /// Renal / genitourinary system.
    /// </summary>
    [JsonStringEnumMemberName("genitourinary")]
    Genitourinary = 8,

    /// <summary>
    /// Otolaryngologic or ophthalmic system.
    /// </summary>
    [JsonStringEnumMemberName("ent_ophthalmic")]
    EntOphthalmic = 9,

    /// <summary>
    /// Sleep or behavioral health domain.
    /// </summary>
    [JsonStringEnumMemberName("behavioral_sleep")]
    BehavioralSleep = 10,

    /// <summary>
    /// Other physiological system.
    /// </summary>
    [JsonStringEnumMemberName("other")]
    Other = 11,
}
