using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Identifies the principal category responsible for a control-plane security audit event.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SecurityAuditActorKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<SecurityAuditActorKind>))]
public enum SecurityAuditActorKind
{
    /// <summary>
    /// Offline host administrator invoking the <c>aimed</c> CLI.
    /// </summary>
    [JsonStringEnumMemberName("cli_admin")]
    CliAdmin = 0,

    /// <summary>
    /// External Telegram sender interacting with the bot worker.
    /// </summary>
    [JsonStringEnumMemberName("telegram_user")]
    TelegramUser = 1,

    /// <summary>
    /// Automated internal security, TTL, or integrity guard.
    /// </summary>
    [JsonStringEnumMemberName("system_guard")]
    SystemGuard = 2,
}
