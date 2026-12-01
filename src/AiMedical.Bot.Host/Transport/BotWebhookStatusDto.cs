namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Represents webhook registration status returned by <c>getWebhookInfo</c> (must be empty for ADR-001 zero-inbound-port polling).
/// </summary>
/// <param name="WebhookEndpoint">Configured webhook endpoint string, or empty/<see langword="null"/> when outbound long-polling is active.</param>
/// <param name="PendingUpdateCount">Number of queued updates on Telegram's servers.</param>
internal sealed record BotWebhookStatusDto(
    string? WebhookEndpoint,
    int PendingUpdateCount);
