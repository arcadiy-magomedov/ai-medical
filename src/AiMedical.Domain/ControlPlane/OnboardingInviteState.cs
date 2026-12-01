using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents the single-use lifecycle state of an onboarding deep-link invite in <c>control.db.onboarding_invites</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<OnboardingInviteState>))]
[JsonConverter(typeof(JsonStringEnumConverter<OnboardingInviteState>))]
public enum OnboardingInviteState
{
    /// <summary>
    /// Issued and awaiting single-use redemption before <c>ExpiresAtUtc</c>.
    /// </summary>
    [JsonStringEnumMemberName("pending")]
    Pending = 0,

    /// <summary>
    /// Successfully redeemed once in an allowlisted private Telegram chat.
    /// </summary>
    [JsonStringEnumMemberName("redeemed")]
    Redeemed = 1,

    /// <summary>
    /// Explicitly revoked by an administrator or superseded during <c>aimed invite regenerate</c>.
    /// </summary>
    [JsonStringEnumMemberName("revoked")]
    Revoked = 2,

    /// <summary>
    /// Silently burned immediately upon detection of <c>/start &lt;token&gt;</c> in a non-private chat (ADR-007).
    /// </summary>
    [JsonStringEnumMemberName("revoked_leaked_in_group")]
    RevokedLeakedInGroup = 3,

    /// <summary>
    /// Expired past its configured TTL window without redemption.
    /// </summary>
    [JsonStringEnumMemberName("expired")]
    Expired = 4,
}
