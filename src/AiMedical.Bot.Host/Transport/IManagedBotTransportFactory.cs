namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Factory creating isolated <see cref="ITelegramBotTransport"/> clients for dynamically provisioned Telegram Managed Bots.
/// </summary>
internal interface IManagedBotTransportFactory
{
    /// <summary>
    /// Creates an outbound HTTPS <see cref="ITelegramBotTransport"/> bound to <paramref name="botToken"/>
    /// after registering the token for log redaction.
    /// </summary>
    /// <param name="botToken">Managed bot API token returned by <c>getManagedBotToken</c>.</param>
    /// <returns>A transport instance for polling and replying as the managed specialist bot.</returns>
    ITelegramBotTransport CreateTransportForToken(string botToken);
}
