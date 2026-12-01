using AiMedical.Bot.Host.Transport;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Dispatches inbound Telegram updates through the deterministic allowlist, group-leak burn, deduplication,
/// per-chat concurrency gate, Topic-to-Patient purpose router, and clinical/trainer workflows.
/// </summary>
internal interface IBotUpdateDispatcher
{
    /// <summary>
    /// Processes a single <see cref="BotInboundUpdate"/> end-to-end.
    /// </summary>
    /// <param name="update">Inbound update descriptor.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous handling operation.</returns>
    Task DispatchUpdateAsync(BotInboundUpdate update, CancellationToken ct = default);
}
