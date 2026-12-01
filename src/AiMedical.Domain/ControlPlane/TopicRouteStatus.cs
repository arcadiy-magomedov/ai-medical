using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents the status of a purpose-isolated Telegram topic route in <c>control.db.topic_patient_routes</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<TopicRouteStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<TopicRouteStatus>))]
public enum TopicRouteStatus
{
    /// <summary>
    /// Route is active and resolves inbound updates for <c>(TelegramChatId, MessageThreadId)</c>.
    /// </summary>
    [JsonStringEnumMemberName("active")]
    Active = 0,

    /// <summary>
    /// Route has been archived (for example, dependant profile archived or topic superseded).
    /// </summary>
    [JsonStringEnumMemberName("archived")]
    Archived = 1,
}
