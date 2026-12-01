using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Represents the lifecycle state of a provisioned account in <c>control.db.accounts</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<AccountStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<AccountStatus>))]
public enum AccountStatus
{
    /// <summary>
    /// Vault provisioned offline; awaiting <c>/start &lt;token&gt;</c> redemption and primary <c>self</c> profile completion.
    /// </summary>
    [JsonStringEnumMemberName("pending_onboarding")]
    PendingOnboarding = 0,

    /// <summary>
    /// Bound to an allowlisted private Telegram chat with an initialized <c>self</c> patient record.
    /// </summary>
    [JsonStringEnumMemberName("active")]
    Active = 1,

    /// <summary>
    /// Temporarily paused by an administrator; inbound updates are silently dropped while preserving encrypted vault state.
    /// </summary>
    [JsonStringEnumMemberName("suspended")]
    Suspended = 2,

    /// <summary>
    /// Permanently revoked by an administrator; allowlist bindings and unconsumed invites are disabled.
    /// </summary>
    [JsonStringEnumMemberName("revoked")]
    Revoked = 3,
}
