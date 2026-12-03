using AiMedical.Bot.Host.Observability;
using Telegram.Bot;

namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Production <see cref="IManagedBotTransportFactory"/> wrapping <see cref="TelegramBotClient"/> over a shared hardened
/// outbound <see cref="HttpClient"/> and registering managed tokens with <see cref="BotSecretRedactor"/>.
/// </summary>
internal sealed class TelegramManagedBotTransportFactory : IManagedBotTransportFactory
{
    private readonly HttpClient _httpClient;
    private readonly BotSecretRedactor _redactor;

    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramManagedBotTransportFactory"/> class.
    /// </summary>
    /// <param name="httpClient">Hardened outbound HTTP client shared across managed bot polling loops.</param>
    /// <param name="redactor">Shared secret redactor scrubbing all managed bot tokens from logs.</param>
    public TelegramManagedBotTransportFactory(HttpClient httpClient, BotSecretRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(redactor);
        _httpClient = httpClient;
        _redactor = redactor;
    }

    /// <inheritdoc />
    public ITelegramBotTransport CreateTransportForToken(string botToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(botToken);
        _redactor.RegisterDynamicSecret(botToken);
        ITelegramBotClient botClient = new TelegramBotClient(botToken.Trim(), _httpClient);
        return new TelegramBotClientAdapter(botClient, _redactor);
    }
}
