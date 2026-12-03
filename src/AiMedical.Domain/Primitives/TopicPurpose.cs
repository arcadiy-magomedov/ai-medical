using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Discriminates the capability and session boundary of a Telegram topic route and <c>CopilotSession</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<TopicPurpose>))]
[JsonConverter(typeof(JsonStringEnumConverter<TopicPurpose>))]
public enum TopicPurpose
{
    /// <summary>
    /// Clinical consultation and lab/document ingestion scope (<see cref="Clinical.IPatientClinicalScope"/>).
    /// </summary>
    [JsonStringEnumMemberName("clinical")]
    Clinical = 0,

    /// <summary>
    /// Dedicated Personal Trainer Forum Topic scope (<see cref="Training.ITrainerPatientScope"/>; always <c>message_thread_id &gt; 0</c>).
    /// </summary>
    [JsonStringEnumMemberName("personal_trainer")]
    PersonalTrainer = 1,

    /// <summary>
    /// Dedicated Clinical Nutritionist Forum Topic scope (always <c>message_thread_id &gt; 0</c>).
    /// </summary>
    [JsonStringEnumMemberName("nutritionist")]
    Nutritionist = 2,

    /// <summary>
    /// Dedicated Diabetologist Forum Topic scope (always <c>message_thread_id &gt; 0</c>).
    /// </summary>
    [JsonStringEnumMemberName("diabetologist")]
    Diabetologist = 3,
}
