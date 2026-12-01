using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Represents a secret-redacted failure raised by <see cref="ITelegramBotTransport"/> during an outbound Telegram Bot API call.
/// </summary>
[SuppressMessage("Major Code Smell", "S3871:Exception types should be \"public\"", Justification = "Executable assembly enforces CA1515 internal visibility.")]
internal sealed class TelegramTransportException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramTransportException"/> class.
    /// </summary>
    public TelegramTransportException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramTransportException"/> class with a redacted message.
    /// </summary>
    /// <param name="message">Secret-scrubbed error message.</param>
    public TelegramTransportException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramTransportException"/> class with a redacted message and inner exception.
    /// </summary>
    /// <param name="message">Secret-scrubbed error message.</param>
    /// <param name="innerException">Inner exception.</param>
    public TelegramTransportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramTransportException"/> class with HTTP/Bot API status and rate-limit metadata.
    /// </summary>
    /// <param name="message">Secret-scrubbed error message.</param>
    /// <param name="statusCode">Optional HTTP or Telegram API status code (for example, <c>401</c>, <c>429</c>, <c>502</c>).</param>
    /// <param name="retryAfterSeconds">Optional <c>retry_after</c> hint in seconds when <paramref name="statusCode"/> is <c>429</c>.</param>
    /// <param name="isTransient">Indicates whether the error is transient and eligible for jittered retry backoff.</param>
    public TelegramTransportException(
        string message,
        int? statusCode,
        int? retryAfterSeconds = null,
        bool isTransient = true)
        : base(message)
    {
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        IsTransient = isTransient;
    }

    /// <summary>
    /// Gets the optional HTTP or Telegram Bot API error code.
    /// </summary>
    public int? StatusCode { get; }

    /// <summary>
    /// Gets the optional <c>retry_after</c> delay in seconds on HTTP <c>429</c>.
    /// </summary>
    public int? RetryAfterSeconds { get; }

    /// <summary>
    /// Gets a value indicating whether the transport failure is transient.
    /// </summary>
    public bool IsTransient { get; }
}
