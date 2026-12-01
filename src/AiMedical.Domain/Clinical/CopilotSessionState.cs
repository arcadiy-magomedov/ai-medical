using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Tracks the state of a purpose-isolated <c>CopilotSession</c> binding in <c>medical.db.copilot_sessions</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<CopilotSessionState>))]
[JsonConverter(typeof(JsonStringEnumConverter<CopilotSessionState>))]
public enum CopilotSessionState
{
    /// <summary>
    /// Active session bound to <c>(PatientId, SessionPurpose)</c>.
    /// </summary>
    [JsonStringEnumMemberName("active")]
    Active = 0,

    /// <summary>
    /// Explicitly closed session.
    /// </summary>
    [JsonStringEnumMemberName("closed")]
    Closed = 1,
}
