using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Identifies a local specialist clinical focus used internally within the encrypted user vault.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SpecialistPersonaKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<SpecialistPersonaKind>))]
public enum SpecialistPersonaKind
{
    /// <summary>
    /// Primary care General Physician coordinating clinical labs, history, and specialist reasoning.
    /// </summary>
    [JsonStringEnumMemberName("general_physician")]
    GeneralPhysician = 0,

    /// <summary>
    /// Evidence-based Clinical Nutritionist aligning dietary patterns, macronutrients, and micronutrient guidance with labs and history.
    /// </summary>
    [JsonStringEnumMemberName("nutritionist")]
    Nutritionist = 2,

    /// <summary>
    /// Diabetologist focusing on glycemic trends, HbA1c, insulin resistance, and cardiometabolic risk coordination.
    /// </summary>
    [JsonStringEnumMemberName("diabetologist")]
    Diabetologist = 3,
}
