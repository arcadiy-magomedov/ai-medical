namespace AiMedical.Bot.Host.Configuration;

/// <summary>
/// Typed configuration bound to <c>AIMED__MINIAPP__*</c> governing the optional Two-Phase E2EE Telegram Mini App
/// static origin and outbound long-polling ciphertext relay (<c>ADR-013</c>, <c>SPEC-13</c>).
/// </summary>
internal sealed record MiniAppOptions
{
    /// <summary>
    /// Configuration section name (<c>AiMed:MiniApp</c>).
    /// </summary>
    public const string SectionName = "AiMed:MiniApp";

    /// <summary>
    /// Gets a value indicating whether Telegram Mini App UI projections and outbound relay long-polling are enabled.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Gets the public HTTPS origin hosting the static Mini App SPA (<c>AIMED__MINIAPP__PUBLICBASEURL</c>).
    /// Must use <c>https://</c> because Telegram requires HTTPS for <c>WebAppInfo</c> URLs.
    /// </summary>
    public string? PublicBaseUrl { get; init; }

    /// <summary>
    /// Gets the optional relay origin (<c>AIMED__MINIAPP__RELAYBASEURL</c>); defaults to <see cref="PublicBaseUrl"/> on same-origin deployments.
    /// </summary>
    public string? RelayBaseUrl { get; init; }

    /// <summary>
    /// Gets the shared host-to-relay bearer credential (<c>AIMED__MINIAPP__HOSTPUBLISHTOKEN</c>, minimum 24 characters when enabled).
    /// </summary>
    public string? HostPublishToken { get; init; }

    /// <summary>
    /// Gets the default UI session time-to-live in minutes (<c>5..10080</c>, default <c>1440</c> = 24 hours).
    /// </summary>
    public int SessionTtlMinutes { get; init; } = 1440;

    /// <summary>
    /// Gets the outbound long-poll wait duration in seconds (<c>1..50</c>, default <c>25</c>).
    /// </summary>
    public int PollWaitSeconds { get; init; } = 25;

    /// <summary>
    /// Gets a value indicating whether loopback <c>http://127.0.0.1</c> or <c>http://localhost</c> relay URLs are permitted for local test harnesses.
    /// </summary>
    public bool AllowLoopbackHttp { get; init; }

    /// <summary>
    /// Gets the normalized effective relay base URL without trailing slash.
    /// </summary>
    public string? EffectiveRelayBaseUrl
    {
        get
        {
            string? candidate = !string.IsNullOrWhiteSpace(RelayBaseUrl) ? RelayBaseUrl : PublicBaseUrl;
            return string.IsNullOrWhiteSpace(candidate) ? null : candidate.Trim().TrimEnd('/');
        }
    }

    /// <summary>
    /// Builds the canonical Two-Phase E2EE Mini App launch URL (<c>{PublicBaseUrl}/#m={mailboxId}&amp;k={bootKeyB64}</c>).
    /// </summary>
    /// <param name="mailboxId">Opaque 128-bit base64url mailbox ID.</param>
    /// <param name="bootKeyB64">Base64url 256-bit <c>K_boot</c> seed.</param>
    /// <returns>Formatted HTTPS URL carrying <c>#m=&amp;k=</c> strictly in the client-only URL fragment.</returns>
    public string BuildLaunchUrl(string mailboxId, string bootKeyB64)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailboxId);
        ArgumentException.ThrowIfNullOrWhiteSpace(bootKeyB64);

        string baseOrigin = (PublicBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        return $"{baseOrigin}/#m={mailboxId}&k={bootKeyB64}";
    }
}
