namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents an allowlisted private-chat binding row in <c>control.db.telegram_bindings</c> mapping <c>(TelegramUserId, TelegramChatId) -&gt; UserId</c>.
/// </summary>
/// <param name="BindingId">Canonical UUIDv7 binding identifier.</param>
/// <param name="UserId">Bound account UUIDv7 identifier.</param>
/// <param name="TelegramUserId">Positive Telegram user ID.</param>
/// <param name="TelegramChatId">Positive private Telegram chat ID.</param>
/// <param name="RedeemedInviteId">UUIDv7 identifier of the single-use invite that established this binding.</param>
/// <param name="IsActive">Indicates whether the binding is currently active.</param>
/// <param name="BoundAtUtc">UTC timestamp when the binding was created.</param>
/// <param name="RevokedAtUtc">UTC timestamp when the binding was revoked, if inactive.</param>
public sealed record TelegramBindingRecord(
    Guid BindingId,
    Guid UserId,
    long TelegramUserId,
    long TelegramChatId,
    Guid RedeemedInviteId,
    bool IsActive,
    DateTimeOffset BoundAtUtc,
    DateTimeOffset? RevokedAtUtc);
