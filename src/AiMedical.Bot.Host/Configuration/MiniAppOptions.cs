namespace AiMedical.Bot.Host.Configuration;

/// <summary>
/// Typed configuration bound to <c>AIMED__MINIAPP__*</c> governing the optional <c>$0/month</c> pure static Telegram Mini App
/// canvas (<c>ADR-013</c>, <c>SPEC-13</c>).
/// </summary>
internal sealed record MiniAppOptions
{
    /// <summary>
    /// Configuration section name (<c>AiMed:MiniApp</c>).
    /// </summary>
    public const string SectionName = "AiMed:MiniApp";

    /// <summary>
    /// Gets a value indicating whether Telegram Mini App UI projections are enabled.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Gets the public HTTPS origin hosting the static Mini App SPA (<c>AIMED__MINIAPP__PUBLICBASEURL</c>).
    /// Must use <c>https://</c> because Telegram requires HTTPS for <c>WebAppInfo</c> URLs.
    /// </summary>
    public string? PublicBaseUrl { get; init; }

    /// <summary>
    /// Gets the default UI session time-to-live in minutes (<c>5..10080</c>, default <c>1440</c> = 24 hours).
    /// </summary>
    public int SessionTtlMinutes { get; init; } = 1440;
}
