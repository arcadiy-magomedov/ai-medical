namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Represents a <c>ReplyKeyboardMarkup</c> button configured via <c>KeyboardButton.WithWebApp</c> so the static Mini App
/// can return structured <c>&lt;= 4,096</c>-byte results through <c>Telegram.WebApp.sendData()</c> (<c>SPEC-13</c>).
/// </summary>
internal sealed record BotWebAppKeyboardButton
{
    /// <summary>Maximum HTTPS launch URL character length permitted by Telegram.</summary>
    public const int MaxWebAppUrlLength = 4096;

    /// <summary>
    /// Initializes a new instance of the <see cref="BotWebAppKeyboardButton"/> class.
    /// </summary>
    /// <param name="text">Localized button label.</param>
    /// <param name="webAppUrl">Absolute <c>https://</c> Mini App URL (<c>&lt;= 4,096</c> chars).</param>
    public BotWebAppKeyboardButton(string text, string webAppUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(webAppUrl);

        string trimmedUrl = webAppUrl.Trim();
        if (trimmedUrl.Length > MaxWebAppUrlLength
            || !Uri.TryCreate(trimmedUrl, UriKind.Absolute, out Uri? parsed)
            || !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Telegram WebApp reply button URL must be an absolute https:// URI <= 4096 characters.", nameof(webAppUrl));
        }

        Text = text.Trim();
        WebAppUrl = trimmedUrl;
    }

    /// <summary>Gets the localized button label.</summary>
    public string Text { get; }

    /// <summary>Gets the validated HTTPS Mini App launch URL.</summary>
    public string WebAppUrl { get; }
}
