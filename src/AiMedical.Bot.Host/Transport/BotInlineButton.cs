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
    /// Initializes a new instance of the <see cref="BotInlineButton"/> record and validates its <c>callback_data</c> byte budget.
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
    }

    /// <summary>
    /// Gets the localized button label.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets the compact <c>1..64</c>-byte callback token.
    /// </summary>
    public string CallbackData { get; }
}
