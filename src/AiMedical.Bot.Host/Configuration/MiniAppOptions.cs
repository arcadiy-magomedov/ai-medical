namespace AiMedical.Bot.Host.Configuration;

/// <summary>
/// Typed configuration bound to <c>AIMED__MINIAPP__PUBLICBASEURL</c> governing the <c>$0/month</c> pure static Telegram Mini App
/// canvas (<c>ADR-013</c>, <c>SPEC-13</c>). Mini Apps are active automatically whenever <see cref="PublicBaseUrl"/> is set.
/// </summary>
internal sealed record MiniAppOptions
{
    /// <summary>
    /// Configuration section name (<c>AiMed:MiniApp</c>).
    /// </summary>
    public const string SectionName = "AiMed:MiniApp";

    /// <summary>
    /// Fixed 24-hour expiration window for static Mini App UI sessions.
    /// </summary>
    public static readonly TimeSpan DefaultSessionTtl = TimeSpan.FromHours(24);

    /// <summary>
    /// Gets the public HTTPS origin hosting the static Mini App SPA (<c>AIMED__MINIAPP__PUBLICBASEURL</c>).
    /// Must use <c>https://</c> because Telegram requires HTTPS for <c>WebAppInfo</c> URLs.
    /// </summary>
    public string? PublicBaseUrl { get; init; }

    /// <summary>
    /// Gets a value indicating whether Telegram Mini App UI projections are active (enabled automatically when <see cref="PublicBaseUrl"/> is configured).
    /// </summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(PublicBaseUrl);
}
