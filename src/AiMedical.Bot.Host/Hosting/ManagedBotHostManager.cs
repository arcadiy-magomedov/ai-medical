using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.ControlPlane;
using AiMedical.Harness.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.Hosting;

/// <summary>
/// Manages dynamic outbound HTTPS long-polling workers for every active Telegram Managed Specialist Bot
/// registered in <c>control.db.managed_specialist_bots</c>, enforcing owner-only access and localized menu commands.
/// </summary>
internal sealed partial class ManagedBotHostManager : IManagedBotHostManager
{
    private readonly ITelegramBotTransport _coordinatorTransport;
    private readonly IManagedBotTransportFactory _transportFactory;
    private readonly IControlPlaneRepository _controlPlane;
    private readonly IBotUpdateDispatcher _dispatcher;
    private readonly IOptions<TelegramOptions> _telegramOptions;
    private readonly BotSecretRedactor _redactor;
    private readonly ILogger<ManagedBotHostManager> _logger;
    private readonly ConcurrentDictionary<long, ManagedBotWorkerEntry> _workers = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private BotIdentityDto? _coordinatorIdentity;
    private int _disposed;

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Composition-root manager wiring coordinator transport, factory, control-plane, dispatcher, options, redactor, and logger.")]
    public ManagedBotHostManager(
        ITelegramBotTransport coordinatorTransport,
        IManagedBotTransportFactory transportFactory,
        IControlPlaneRepository controlPlane,
        IBotUpdateDispatcher dispatcher,
        IOptions<TelegramOptions> telegramOptions,
        BotSecretRedactor redactor,
        ILogger<ManagedBotHostManager>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(coordinatorTransport);
        ArgumentNullException.ThrowIfNull(transportFactory);
        ArgumentNullException.ThrowIfNull(controlPlane);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(telegramOptions);
        ArgumentNullException.ThrowIfNull(redactor);

        _coordinatorTransport = coordinatorTransport;
        _transportFactory = transportFactory;
        _controlPlane = controlPlane;
        _dispatcher = dispatcher;
        _telegramOptions = telegramOptions;
        _redactor = redactor;
        _logger = logger ?? NullLogger<ManagedBotHostManager>.Instance;
    }

    /// <inheritdoc />
    public BotIdentityDto? CoordinatorIdentity => Volatile.Read(ref _coordinatorIdentity);

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Managed bot startup errors for one specialist bot must not prevent the coordinator bot from serving users.")]
    public async Task InitializeCoordinatorAsync(BotIdentityDto coordinatorIdentity, CancellationToken stoppingToken)
    {
        ArgumentNullException.ThrowIfNull(coordinatorIdentity);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Volatile.Write(ref _coordinatorIdentity, coordinatorIdentity);

        await RegisterLocalizedMenuCommandsAsync(_coordinatorTransport, isDedicatedSpecialistBot: false, stoppingToken).ConfigureAwait(false);

        IReadOnlyList<ManagedSpecialistBotRecord> activeBots = await _controlPlane
            .ListManagedSpecialistBotsAsync(userId: null, activeOnly: true, stoppingToken)
            .ConfigureAwait(false);

        foreach (ManagedSpecialistBotRecord botRecord in activeBots)
        {
            try
            {
                await EnsureManagedBotWorkerRunningAsync(botRecord, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogManagedBotStartupFailure(_logger, botRecord.BotUsername, _redactor.RedactException(ex));
            }
        }
    }

    /// <inheritdoc />
    public async Task EnsureManagedBotWorkerRunningAsync(ManagedSpecialistBotRecord botRecord, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(botRecord);
        if (!botRecord.IsActive || _workers.ContainsKey(botRecord.ManagedBotUserId))
        {
            return;
        }

        await _coordinatorTransport
            .SetManagedBotAccessSettingsAsync(botRecord.ManagedBotUserId, isAccessRestricted: true, addedUserIds: null, ct)
            .ConfigureAwait(false);

        string managedToken = await _coordinatorTransport
            .GetManagedBotTokenAsync(botRecord.ManagedBotUserId, ct)
            .ConfigureAwait(false);
        _redactor.RegisterDynamicSecret(managedToken);

        ITelegramBotTransport managedTransport = _transportFactory.CreateTransportForToken(managedToken);
        await managedTransport.DeleteWebhookAsync(dropPendingUpdates: false, ct).ConfigureAwait(false);
        await RegisterLocalizedMenuCommandsAsync(managedTransport, isDedicatedSpecialistBot: true, ct).ConfigureAwait(false);

        CancellationToken workerToken = _shutdownCts.Token;
        Task loopTask = Task.Run(
            () => RunManagedBotPollingLoopAsync(botRecord, managedTransport, workerToken),
            CancellationToken.None);

        ManagedBotWorkerEntry entry = new(botRecord, managedTransport, loopTask);
        if (!_workers.TryAdd(botRecord.ManagedBotUserId, entry))
        {
            return;
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            string personaLabel = botRecord.PersonaKind.ToString();
            LogManagedBotWorkerStarted(_logger, botRecord.BotUsername, personaLabel);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        Task[] tasks = _workers.Values.Select(static w => w.PollingTask).ToArray();
        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected during cooperative worker shutdown.
            }
        }

        _workers.Clear();
        _shutdownCts.Dispose();
    }

    private static async Task RegisterLocalizedMenuCommandsAsync(
        ITelegramBotTransport transport,
        bool isDedicatedSpecialistBot,
        CancellationToken ct)
    {
        await transport.SetMyCommandsAsync(
            RichMessageFormatter.BuildMenuCommands(LanguageMirroringService.EnglishLocale, isDedicatedSpecialistBot),
            languageCode: null,
            ct).ConfigureAwait(false);

        await transport.SetMyCommandsAsync(
            RichMessageFormatter.BuildMenuCommands(LanguageMirroringService.RussianLocale, isDedicatedSpecialistBot),
            languageCode: "ru",
            ct).ConfigureAwait(false);

        await transport.SetMyCommandsAsync(
            RichMessageFormatter.BuildMenuCommands(LanguageMirroringService.CzechLocale, isDedicatedSpecialistBot),
            languageCode: "cs",
            ct).ConfigureAwait(false);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Long-polling worker for a managed bot must survive transient network failures with backoff.")]
    private async Task RunManagedBotPollingLoopAsync(
        ManagedSpecialistBotRecord botRecord,
        ITelegramBotTransport managedTransport,
        CancellationToken stoppingToken)
    {
        TelegramOptions options = _telegramOptions.Value;
        int? nextOffset = null;
        int consecutiveFailures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                IReadOnlyList<BotInboundUpdate> batch = await managedTransport
                    .GetUpdatesAsync(nextOffset, options.PollLimit, options.PollTimeoutSeconds, stoppingToken)
                    .ConfigureAwait(false);

                foreach (BotInboundUpdate rawUpdate in batch)
                {
                    if (rawUpdate.UpdateId >= (nextOffset ?? long.MinValue) && rawUpdate.UpdateId < int.MaxValue)
                    {
                        nextOffset = (int)rawUpdate.UpdateId + 1;
                    }

                    BotInboundUpdate tagged = rawUpdate with
                    {
                        // Offset UpdateId into a managed-bot namespace so coordinator and managed bot update IDs never collide in processed_updates.
                        UpdateId = (botRecord.ManagedBotUserId * 1_000_000_000L) + rawUpdate.UpdateId,
                        DedicatedBotPersona = botRecord.PersonaKind,
                    };

                    await DispatchManagedBotUpdateSafelyAsync(botRecord, tagged, managedTransport, stoppingToken).ConfigureAwait(false);
                }

                consecutiveFailures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                TimeSpan delay = TelegramPollingBackgroundService.ComputeBackoffDelay(consecutiveFailures);
                if (_logger.IsEnabled(LogLevel.Warning))
                {
                    string redacted = _redactor.RedactException(ex);
                    LogManagedBotPollFailure(_logger, botRecord.BotUsername, consecutiveFailures, redacted);
                }

                try
                {
                    await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Isolated per-update error boundary for managed bot polling.")]
    private async Task DispatchManagedBotUpdateSafelyAsync(
        ManagedSpecialistBotRecord botRecord,
        BotInboundUpdate taggedUpdate,
        ITelegramBotTransport managedTransport,
        CancellationToken stoppingToken)
    {
        try
        {
            await _dispatcher.DispatchUpdateAsync(taggedUpdate, managedTransport, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_logger.IsEnabled(LogLevel.Error))
            {
                string redacted = _redactor.RedactException(ex);
                LogManagedBotDispatchFailure(_logger, botRecord.BotUsername, taggedUpdate.UpdateId, redacted);
            }
        }
    }

    private sealed record ManagedBotWorkerEntry(
        ManagedSpecialistBotRecord Record,
        ITelegramBotTransport Transport,
        Task PollingTask);

    [LoggerMessage(EventId = 1201, Level = LogLevel.Information, Message = "Started outbound polling worker for managed specialist bot @{BotUsername} ({PersonaKind}).")]
    private static partial void LogManagedBotWorkerStarted(ILogger logger, string botUsername, string personaKind);

    [LoggerMessage(EventId = 1202, Level = LogLevel.Warning, Message = "Managed specialist bot @{BotUsername} startup skipped: {RedactedError}")]
    private static partial void LogManagedBotStartupFailure(ILogger logger, string botUsername, string redactedError);

    [LoggerMessage(EventId = 1203, Level = LogLevel.Warning, Message = "Managed specialist bot @{BotUsername} poll retry #{Attempt}: {RedactedError}")]
    private static partial void LogManagedBotPollFailure(ILogger logger, string botUsername, int attempt, string redactedError);

    [LoggerMessage(EventId = 1204, Level = LogLevel.Error, Message = "Managed specialist bot @{BotUsername} failed update {UpdateId}: {RedactedError}")]
    private static partial void LogManagedBotDispatchFailure(ILogger logger, string botUsername, long updateId, string redactedError);
}
