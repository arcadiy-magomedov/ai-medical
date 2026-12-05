namespace AiMedical.Bot.Host.MiniApp;

/// <summary>
/// Outcome of verifying a Telegram Mini App <c>initData</c> query string against a pinned bot token and lifetime window (<c>SPEC-13</c> Section 2.1, <c>F18</c>).
/// </summary>
/// <param name="IsValid">True when the HMAC-SHA256 signature, user payload, and timestamp predicates all succeeded.</param>
/// <param name="TelegramUserId">Authenticated Telegram user ID (<c>&gt; 0</c> when valid).</param>
/// <param name="AuthDateUtc">Authenticated <c>auth_date</c> UTC timestamp.</param>
/// <param name="RejectReason">Deterministic non-PHI diagnostic token when <paramref name="IsValid"/> is <see langword="false"/>.</param>
internal sealed record TelegramInitDataVerificationResult(
    bool IsValid,
    long TelegramUserId,
    DateTimeOffset AuthDateUtc,
    string? RejectReason = null);
