using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Identifies a local specialist agent persona that can collaborate in-process within an encrypted user vault
/// and be exposed via a dedicated Telegram Managed Bot or Forum Topic.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SpecialistPersonaKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<SpecialistPersonaKind>))]
public enum SpecialistPersonaKind
{
    /// <summary>
    /// Primary care General Physician coordinating clinical labs, history, and specialist consults.
    /// </summary>
    [JsonStringEnumMemberName("general_physician")]
    GeneralPhysician = 0,

    /// <summary>
    /// Personal Trainer managing strength programming, workout logs, and progression charts with read-only medical safety context.
    /// </summary>
    [JsonStringEnumMemberName("personal_trainer")]
    PersonalTrainer = 1,

    /// <summary>
    /// Evidence-based Clinical Nutritionist aligning dietary patterns, macronutrients, and micronutrient guidance with labs and training load.
    /// </summary>
    [JsonStringEnumMemberName("nutritionist")]
    Nutritionist = 2,

    /// <summary>
    /// Diabetologist focusing on glycemic trends, HbA1c, insulin resistance, and cardiometabolic risk coordination.
    /// </summary>
    [JsonStringEnumMemberName("diabetologist")]
    Diabetologist = 3,
}
