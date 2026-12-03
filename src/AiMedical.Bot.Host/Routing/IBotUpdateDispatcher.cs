using AiMedical.Bot.Host.Transport;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Dispatches inbound Telegram updates through the deterministic allowlist, group-leak burn, deduplication,
/// per-chat concurrency gate, Topic-to-Patient purpose router, and clinical/trainer workflows.
/// </summary>
internal interface IBotUpdateDispatcher
{
    /// <summary>
    /// Processes a single <see cref="BotInboundUpdate"/> end-to-end using the primary coordinator transport.
    /// </summary>
    /// <param name="update">Inbound update descriptor.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous handling operation.</returns>
    Task DispatchUpdateAsync(BotInboundUpdate update, CancellationToken ct = default);

    /// <summary>
    /// Processes a single <see cref="BotInboundUpdate"/> end-to-end using an optional per-managed-bot <paramref name="transportOverride"/>.
    /// </summary>
    /// <param name="update">Inbound update descriptor.</param>
    /// <param name="transportOverride">Optional transport bound to a Managed Specialist Bot; <see langword="null"/> uses the coordinator transport.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous handling operation.</returns>
    Task DispatchUpdateAsync(
        BotInboundUpdate update,
        ITelegramBotTransport? transportOverride,
        CancellationToken ct = default) =>
        DispatchUpdateAsync(update, ct);
}
