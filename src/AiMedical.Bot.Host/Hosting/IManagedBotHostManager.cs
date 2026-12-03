using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.ControlPlane;

namespace AiMedical.Bot.Host.Hosting;

/// <summary>
/// Coordinates Telegram menu command registration and live outbound long-polling loops for dynamically provisioned
/// Telegram Managed Specialist Bots owned by the coordinator bot.
/// </summary>
internal interface IManagedBotHostManager : IAsyncDisposable
{
    /// <summary>
    /// Gets the verified coordinator bot identity discovered via <c>getMe</c>, when available.
    /// </summary>
    BotIdentityDto? CoordinatorIdentity { get; }

    /// <summary>
    /// Registers coordinator menu commands and starts outbound polling workers for all active managed specialist bots persisted in <c>control.db</c>.
    /// </summary>
    /// <param name="coordinatorIdentity">Verified coordinator bot identity from <c>getMe</c>.</param>
    /// <param name="stoppingToken">Host shutdown token.</param>
    /// <returns>A task representing initialization.</returns>
    Task InitializeCoordinatorAsync(BotIdentityDto coordinatorIdentity, CancellationToken stoppingToken);

    /// <summary>
    /// Locks down access to the owner, fetches the managed bot token, registers commands, and starts a dedicated
    /// outbound polling loop for <paramref name="botRecord"/> without restarting the daemon.
    /// </summary>
    /// <param name="botRecord">Persisted managed specialist bot metadata.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing worker activation.</returns>
    Task EnsureManagedBotWorkerRunningAsync(ManagedSpecialistBotRecord botRecord, CancellationToken ct);
}
