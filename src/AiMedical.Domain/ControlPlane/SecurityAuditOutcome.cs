using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents the authorization or guard outcome recorded on a security audit event.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SecurityAuditOutcome>))]
[JsonConverter(typeof(JsonStringEnumConverter<SecurityAuditOutcome>))]
public enum SecurityAuditOutcome
{
    /// <summary>
    /// Operation passed security checks and succeeded.
    /// </summary>
    [JsonStringEnumMemberName("allowed")]
    Allowed = 0,

    /// <summary>
    /// Operation was denied or silently dropped by a security gate.
    /// </summary>
    [JsonStringEnumMemberName("denied")]
    Denied = 1,

    /// <summary>
    /// Artifact was placed into pre-commit quarantine pending safe resolution.
    /// </summary>
    [JsonStringEnumMemberName("quarantined")]
    Quarantined = 2,

    /// <summary>
    /// Guard encountered an integrity or runtime failure and failed closed.
    /// </summary>
    [JsonStringEnumMemberName("error")]
    Error = 3,
}
