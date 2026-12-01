using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Classifies atomic redemption outcomes for <c>/start &lt;token&gt;</c> deep-link handshakes.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<InviteRedemptionStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<InviteRedemptionStatus>))]
public enum InviteRedemptionStatus
{
    /// <summary>
    /// Invite was valid, unconsumed, and atomically bound to the private Telegram sender and chat.
    /// </summary>
    [JsonStringEnumMemberName("redeemed")]
    Redeemed = 0,

    /// <summary>
    /// No pending invite matched the constant-time 32-byte SHA-256 digest comparison.
    /// </summary>
    [JsonStringEnumMemberName("not_found_or_invalid")]
    NotFoundOrInvalid = 1,

    /// <summary>
    /// Matched invite had already passed <c>ExpiresAtUtc</c>.
    /// </summary>
    [JsonStringEnumMemberName("expired")]
    Expired = 2,

    /// <summary>
    /// Matched invite was already redeemed in a previous transaction.
    /// </summary>
    [JsonStringEnumMemberName("already_redeemed")]
    AlreadyRedeemed = 3,

    /// <summary>
    /// Matched invite was revoked or previously burned due to non-private chat leakage.
    /// </summary>
    [JsonStringEnumMemberName("revoked")]
    Revoked = 4,

    /// <summary>
    /// Owning account is suspended or revoked and cannot complete onboarding.
    /// </summary>
    [JsonStringEnumMemberName("account_unavailable")]
    AccountUnavailable = 5,

    /// <summary>
    /// Telegram user or private chat is already bound to another active account.
    /// </summary>
    [JsonStringEnumMemberName("telegram_already_bound")]
    TelegramAlreadyBound = 6,
}
