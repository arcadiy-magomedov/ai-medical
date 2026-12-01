using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Identifies a patient's relationship to the provisioned household account holder.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<PatientRelationship>))]
[JsonConverter(typeof(JsonStringEnumConverter<PatientRelationship>))]
public enum PatientRelationship
{
    /// <summary>
    /// Primary account holder (<c>message_thread_id == 0</c> for clinical chat; <c>&gt; 0</c> for Personal Trainer Forum Topic).
    /// </summary>
    [JsonStringEnumMemberName("self")]
    Self = 0,

    /// <summary>
    /// Child dependant isolated in dedicated Forum Topics (<c>message_thread_id &gt; 0</c>).
    /// </summary>
    [JsonStringEnumMemberName("child")]
    Child = 1,

    /// <summary>
    /// Adult or other household dependant isolated in dedicated Forum Topics (<c>message_thread_id &gt; 0</c>).
    /// </summary>
    [JsonStringEnumMemberName("dependant")]
    Dependant = 2,
}
