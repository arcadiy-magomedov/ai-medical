using System.Text;

namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Represents an inline keyboard button enforcing Telegram's strict <c>1..64</c> UTF-8 byte <c>callback_data</c> limit.
/// </summary>
internal sealed record BotInlineButton
{
    /// <summary>
    /// Maximum UTF-8 byte length permitted by Telegram Bot API for <see cref="CallbackData"/>.
    /// </summary>
    public const int MaxCallbackDataBytes = 64;

    /// <summary>
    /// Initializes a new callback-data <see cref="BotInlineButton"/> and validates its <c>callback_data</c> byte budget.
    /// </summary>
    /// <param name="text">Localized button label.</param>
    /// <param name="callbackData">Compact server-indexed callback token (<c>1..64</c> UTF-8 bytes; zero PHI).</param>
    public BotInlineButton(string text, string callbackData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(callbackData);

        int byteCount = Encoding.UTF8.GetByteCount(callbackData);
        if (byteCount is < 1 or > MaxCallbackDataBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(callbackData),
                byteCount,
                $"Telegram callback_data must be between 1 and {MaxCallbackDataBytes} UTF-8 bytes.");
        }

        Text = text.Trim();
        CallbackData = callbackData;
        Url = null;
        WebAppUrl = null;
    }

    private BotInlineButton(string text, string url, bool isWebApp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        string trimmedUrl = url.Trim();
        if (isWebApp
            && (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out Uri? parsed)
                || !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Telegram WebApp inline button URL must be an absolute https:// URI.", nameof(url));
        }

        Text = text.Trim();
        CallbackData = string.Empty;
        Url = isWebApp ? null : trimmedUrl;
        WebAppUrl = isWebApp ? trimmedUrl : null;
    }

    /// <summary>
    /// Creates an HTTPS/Telegram URL inline keyboard button (for example, topic deep links or Managed Bot creation links).
    /// </summary>
    /// <param name="text">Localized button label.</param>
    /// <param name="url">Target HTTPS or <c>tg://</c> URL.</param>
    /// <returns>A URL-backed <see cref="BotInlineButton"/>.</returns>
    public static BotInlineButton FromUrl(string text, string url) =>
        new(text, url, isWebApp: false);

    /// <summary>
    /// Creates a Telegram Mini App (<c>WebAppInfo</c>) inline keyboard button compatible with Forum Topics and Managed Bots (<c>SPEC-13</c> Section 1.1).
    /// </summary>
    /// <param name="text">Localized button label.</param>
    /// <param name="webAppUrl">Target HTTPS Mini App URL (carrying <c>#m=...&amp;k=...</c> fragment).</param>
    /// <returns>A Mini App <see cref="BotInlineButton"/>.</returns>
    public static BotInlineButton FromWebApp(string text, string webAppUrl) =>
        new(text, webAppUrl, isWebApp: true);

    /// <summary>
    /// Gets the localized button label.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets the compact <c>1..64</c>-byte callback token (empty for URL and WebApp buttons).
    /// </summary>
    public string CallbackData { get; }

    /// <summary>
    /// Gets the optional target URL for URL-type inline buttons.
    /// </summary>
    public string? Url { get; }

    /// <summary>
    /// Gets the optional HTTPS Mini App URL for <c>InlineKeyboardButton.WithWebApp</c> buttons (<c>SPEC-13</c>).
    /// </summary>
    public string? WebAppUrl { get; }

    /// <summary>
    /// Gets a value indicating whether this button navigates to <see cref="Url"/> instead of emitting a callback query.
    /// </summary>
    public bool IsUrlButton => !string.IsNullOrWhiteSpace(Url);

    /// <summary>
    /// Gets a value indicating whether this button launches a Telegram Mini App at <see cref="WebAppUrl"/>.
    /// </summary>
    public bool IsWebAppButton => !string.IsNullOrWhiteSpace(WebAppUrl);
}
