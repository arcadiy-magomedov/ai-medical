using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Discriminates the capability and session boundary of a patient route and <c>CopilotSession</c>.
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
    /// Clinical Nutritionist session scope.
    /// </summary>
    [JsonStringEnumMemberName("nutritionist")]
    Nutritionist = 2,

    /// <summary>
    /// Diabetologist session scope.
    /// </summary>
    [JsonStringEnumMemberName("diabetologist")]
    Diabetologist = 3,
}
