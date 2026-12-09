namespace AiMedical.Bot.Host.Configuration;

/// <summary>
/// Typed configuration options bound to <c>TELEGRAM__*</c> governing outbound HTTPS long-polling against <c>api.telegram.org</c>.
/// </summary>
internal sealed record TelegramOptions
{
    private const string RedactedPlaceholder = "[REDACTED]";

    /// <summary>
    /// Configuration section name (<c>Telegram</c>).
    /// </summary>
    public const string SectionName = "Telegram";

    /// <summary>
    /// Gets the Telegram Bot API credential (<c>TELEGRAM__BOTTOKEN</c>); strictly redacted in <see cref="ToString"/> and all logs.
    /// </summary>
    public string BotToken { get; init; } = string.Empty;

    /// <summary>
    /// Gets the expected bot username without a leading <c>@</c> (<c>TELEGRAM__BOTUSERNAME</c>).
    /// </summary>
    public string BotUsername { get; init; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether startup verifies <c>HasTopicsEnabled == true</c> via <c>GetMe</c> (default <see langword="false"/> for single private chat mode).
    /// </summary>
    public bool RequireTopicsEnabled { get; init; }

    /// <summary>
    /// Gets the server-side long-polling timeout in seconds passed to <c>getUpdates</c> (<c>1..50</c>, default <c>30</c>).
    /// </summary>
    public int PollTimeoutSeconds { get; init; } = 30;

    /// <summary>
    /// Gets the maximum number of updates fetched per <c>getUpdates</c> batch (<c>1..100</c>, default <c>100</c>).
    /// </summary>
    public int PollLimit { get; init; } = 100;

    /// <summary>
    /// Gets the normalized bot username trimmed and stripped of any leading <c>@</c>.
    /// </summary>
    public string NormalizedBotUsername => BotUsername.Trim().TrimStart('@');

    /// <summary>
    /// Returns a diagnostic representation with <see cref="BotToken"/> strictly redacted.
    /// </summary>
    /// <returns>A secret-safe string representation.</returns>
    public override string ToString()
    {
        string tokenDisplay = string.IsNullOrEmpty(BotToken) ? "empty" : RedactedPlaceholder;
        return $"TelegramOptions {{ BotUsername = {NormalizedBotUsername}, BotToken = {tokenDisplay}, RequireTopicsEnabled = {RequireTopicsEnabled}, PollTimeoutSeconds = {PollTimeoutSeconds}, PollLimit = {PollLimit} }}";
    }
}
