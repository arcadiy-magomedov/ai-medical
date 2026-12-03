using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.ControlPlane;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.Hosting;

/// <summary>
/// Zero-inbound-port outbound HTTPS long-polling worker (<c>specs/04</c> Section 3) driving <see cref="ITelegramBotTransport"/>
/// with startup webhook/topic verification, <c>processed_updates</c> retention pruning, decorrelated exponential backoff with CSPRNG jitter,
/// and graceful <see cref="CancellationToken"/> shutdown.
/// </summary>
internal sealed partial class TelegramPollingBackgroundService : BackgroundService
{
    private const int MaxBackoffExponent = 6;
    private const int MaxCeilingMilliseconds = 60_000;
    private static readonly TimeSpan _unauthorizedCircuitSleep = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _pruneCadence = TimeSpan.FromHours(1);
    private static readonly TimeSpan _processedUpdatesRetention = TimeSpan.FromDays(7);

    private readonly ITelegramBotTransport _transport;
    private readonly IBotUpdateDispatcher _dispatcher;
    private readonly IControlPlaneRepository _controlPlane;
    private readonly BotHostStartupInitializer _startupInitializer;
    private readonly IOptions<TelegramOptions> _telegramOptions;
    private readonly TimeProvider _timeProvider;
    private readonly BotSecretRedactor _redactor;
    private readonly IHostApplicationLifetime? _appLifetime;
    private readonly IManagedBotHostManager? _managedBotHostManager;
    private readonly ILogger<TelegramPollingBackgroundService> _logger;
    private readonly ConcurrentDictionary<long, Task> _inFlightDispatches = new();
    private long _nextDispatchSequence;

    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramPollingBackgroundService"/> class.
    /// </summary>
    /// <param name="transport">Telegram outbound polling transport.</param>
    /// <param name="dispatcher">Update dispatcher.</param>
    /// <param name="controlPlane">Control-plane repository.</param>
    /// <param name="startupInitializer">Idempotent startup vault and schema migrator.</param>
    /// <param name="telegramOptions">Validated Telegram configuration.</param>
    /// <param name="timeProvider">Optional deterministic clock source.</param>
    /// <param name="redactor">Optional secret redactor.</param>
    /// <param name="appLifetime">Optional host application lifetime used to stop on fatal configuration mismatch.</param>
    /// <param name="logger">Optional PHI-safe logger.</param>
    /// <param name="managedBotHostManager">Optional managed specialist bot worker coordinator.</param>
    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Hosted worker service receiving transport, dispatcher, control-plane, startup initializer, options, clock, lifetime, and managed bot coordinator.")]
    public TelegramPollingBackgroundService(
        ITelegramBotTransport transport,
        IBotUpdateDispatcher dispatcher,
        IControlPlaneRepository controlPlane,
        BotHostStartupInitializer startupInitializer,
        IOptions<TelegramOptions> telegramOptions,
        TimeProvider? timeProvider = null,
        BotSecretRedactor? redactor = null,
        IHostApplicationLifetime? appLifetime = null,
        ILogger<TelegramPollingBackgroundService>? logger = null,
        IManagedBotHostManager? managedBotHostManager = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(controlPlane);
        ArgumentNullException.ThrowIfNull(startupInitializer);
        ArgumentNullException.ThrowIfNull(telegramOptions);

        _transport = transport;
        _dispatcher = dispatcher;
        _controlPlane = controlPlane;
        _startupInitializer = startupInitializer;
        _telegramOptions = telegramOptions;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _redactor = redactor ?? new BotSecretRedactor(telegramOptions.Value);
        _appLifetime = appLifetime;
        _logger = logger ?? NullLogger<TelegramPollingBackgroundService>.Instance;
        _managedBotHostManager = managedBotHostManager;
        if (_managedBotHostManager is not null && _dispatcher is BotUpdateDispatcher concreteDispatcher)
        {
            concreteDispatcher.AttachManagedBotHostManager(_managedBotHostManager);
        }
    }

    /// <summary>
    /// Computes a deterministic-ceiling, CSPRNG-jittered retry delay for consecutive polling failures (<c>specs/04</c> Section 3.2).
    /// </summary>
    /// <param name="consecutiveFailures">1-based consecutive failure count (<c>&gt;= 1</c>).</param>
    /// <param name="retryAfterSeconds">Optional Telegram <c>429</c> <c>retry_after</c> hint in seconds.</param>
    /// <returns>The computed backoff <see cref="TimeSpan"/>.</returns>
    public static TimeSpan ComputeBackoffDelay(int consecutiveFailures, int? retryAfterSeconds = null)
    {
        if (retryAfterSeconds is > 0)
        {
            int jitterMs = RandomNumberGenerator.GetInt32(250, 1001);
            return TimeSpan.FromSeconds(retryAfterSeconds.Value) + TimeSpan.FromMilliseconds(jitterMs);
        }

        int clampedAttempt = Math.Clamp(consecutiveFailures, 1, MaxBackoffExponent + 1);
        int rawCeilingMs = 1000 * (1 << Math.Min(clampedAttempt - 1, MaxBackoffExponent));
        int ceilingMs = Math.Min(MaxCeilingMilliseconds, rawCeilingMs);
        int halfCeilingMs = ceilingMs / 2;
        int csprngJitterMs = RandomNumberGenerator.GetInt32(0, halfCeilingMs + 1);
        return TimeSpan.FromMilliseconds(halfCeilingMs + csprngJitterMs);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _startupInitializer.InitializeAsync(stoppingToken).ConfigureAwait(false);

        BotIdentityDto? verifiedIdentity = await CompleteStartupHandshakeAsync(stoppingToken).ConfigureAwait(false);
        if (verifiedIdentity is null)
        {
            _appLifetime?.StopApplication();
            return;
        }

        if (_managedBotHostManager is not null)
        {
            await _managedBotHostManager.InitializeCoordinatorAsync(verifiedIdentity, stoppingToken).ConfigureAwait(false);
        }

        try
        {
            await RunPollingLoopAsync(stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            if (_managedBotHostManager is not null)
            {
                await _managedBotHostManager.DisposeAsync().ConfigureAwait(false);
            }
        }

        LogPollingLoopStopped(_logger);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Long-polling daemon must recover from transient network/API errors with jittered backoff without crashing.")]
    private async Task RunPollingLoopAsync(CancellationToken stoppingToken)
    {
        TelegramOptions options = _telegramOptions.Value;
        int? nextOffset = null;
        int consecutiveFailures = 0;
        DateTimeOffset lastPrunedAtUtc = DateTimeOffset.MinValue;

        LogPollingLoopStarted(_logger, options.NormalizedBotUsername);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    lastPrunedAtUtc = await MaybePruneProcessedUpdatesAsync(lastPrunedAtUtc, stoppingToken).ConfigureAwait(false);
                    nextOffset = await PollAndDispatchBatchAsync(options, nextOffset, stoppingToken).ConfigureAwait(false);
                    consecutiveFailures = 0;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    consecutiveFailures++;
                    await HandlePollingFailureAsync(ex, consecutiveFailures, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await DrainInFlightDispatchesAsync().ConfigureAwait(false);
        }
    }

    private async Task<int?> PollAndDispatchBatchAsync(
        TelegramOptions options,
        int? nextOffset,
        CancellationToken stoppingToken)
    {
        IReadOnlyList<BotInboundUpdate> batch = await _transport.GetUpdatesAsync(
            offset: nextOffset,
            limit: options.PollLimit,
            timeoutSeconds: options.PollTimeoutSeconds,
            ct: stoppingToken).ConfigureAwait(false);

        int? updatedOffset = nextOffset;
        foreach (BotInboundUpdate update in batch)
        {
            stoppingToken.ThrowIfCancellationRequested();
            StartTrackedUpdateDispatch(update, stoppingToken);
            updatedOffset = checked((int)(update.UpdateId + 1));
        }

        return updatedOffset;
    }

    private void StartTrackedUpdateDispatch(BotInboundUpdate update, CancellationToken stoppingToken)
    {
        long sequenceId = Interlocked.Increment(ref _nextDispatchSequence);
        Task dispatchTask = DispatchUpdateInBackgroundAsync(update, stoppingToken);
        if (dispatchTask.IsCompleted)
        {
            return;
        }

        _inFlightDispatches[sequenceId] = dispatchTask;
        _ = dispatchTask.ContinueWith(
            static (completedTask, state) =>
            {
                _ = completedTask;
                (ConcurrentDictionary<long, Task> tracker, long id) = ((ConcurrentDictionary<long, Task>, long))state!;
                tracker.TryRemove(id, out _);
            },
            (_inFlightDispatches, sequenceId),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Background per-update turn fault boundary logs redacted diagnostics without crashing the long-polling loop.")]
    private async Task DispatchUpdateInBackgroundAsync(BotInboundUpdate update, CancellationToken stoppingToken)
    {
        try
        {
            await _dispatcher.DispatchUpdateAsync(update, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful cancellation while draining in-flight turns on shutdown.
        }
        catch (Exception ex)
        {
            LogUpdateDispatchFailure(_logger, update.UpdateId, _redactor.RedactException(ex));
        }
    }

    private async Task DrainInFlightDispatchesAsync()
    {
        while (!_inFlightDispatches.IsEmpty)
        {
            Task[] snapshot = [.. _inFlightDispatches.Values];
            if (snapshot.Length == 0)
            {
                break;
            }

            await Task.WhenAll(snapshot).ConfigureAwait(false);
        }
    }

    private Task HandlePollingFailureAsync(Exception ex, int consecutiveFailures, CancellationToken stoppingToken)
    {
        if (ex is TelegramTransportException { StatusCode: 401 } unauthorized)
        {
            if (_logger.IsEnabled(LogLevel.Critical))
            {
                string redactedError = _redactor.RedactException(unauthorized);
                LogUnauthorizedCircuitBreaker(_logger, redactedError);
            }

            return DelaySafelyAsync(_unauthorizedCircuitSleep, stoppingToken);
        }

        int? retryAfter = (ex as TelegramTransportException)?.RetryAfterSeconds;
        TimeSpan delay = ComputeBackoffDelay(consecutiveFailures, retryAfter);
        LogTransientPollRetry(_logger, consecutiveFailures, (long)delay.TotalMilliseconds, _redactor.RedactException(ex));
        return DelaySafelyAsync(delay, stoppingToken);
    }

    private async Task<BotIdentityDto?> CompleteStartupHandshakeAsync(CancellationToken stoppingToken)
    {
        TelegramOptions options = _telegramOptions.Value;
        int consecutiveFailures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                BotWebhookStatusDto webhook = await _transport.GetWebhookStatusAsync(stoppingToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(webhook.WebhookEndpoint))
                {
                    await _transport.DeleteWebhookAsync(dropPendingUpdates: false, stoppingToken).ConfigureAwait(false);
                    LogWebhookCleared(_logger);
                }

                BotIdentityDto me = await _transport.GetMeAsync(stoppingToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(options.NormalizedBotUsername)
                    && !string.IsNullOrWhiteSpace(me.Username)
                    && !string.Equals(me.Username.TrimStart('@'), options.NormalizedBotUsername, StringComparison.OrdinalIgnoreCase))
                {
                    LogCriticalIdentityMismatch(_logger, options.NormalizedBotUsername);
                    return null;
                }

                if (options.RequireTopicsEnabled && !me.HasTopicsEnabled && !me.CanManageBots)
                {
                    LogCriticalTopicsDisabled(_logger, options.NormalizedBotUsername);
                    return null;
                }

                return me;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return null;
            }
            catch (TelegramTransportException ex) when (ex.StatusCode == 401)
            {
                if (_logger.IsEnabled(LogLevel.Critical))
                {
                    string redactedError = _redactor.RedactException(ex);
                    LogUnauthorizedCircuitBreaker(_logger, redactedError);
                }

                return null;
            }
            catch (TelegramTransportException ex)
            {
                consecutiveFailures++;
                TimeSpan delay = ComputeBackoffDelay(consecutiveFailures, ex.RetryAfterSeconds);
                LogTransientPollRetry(_logger, consecutiveFailures, (long)delay.TotalMilliseconds, _redactor.RedactException(ex));
                await DelaySafelyAsync(delay, stoppingToken).ConfigureAwait(false);
            }
        }

        return null;
    }

    private async Task<DateTimeOffset> MaybePruneProcessedUpdatesAsync(
        DateTimeOffset lastPrunedAtUtc,
        CancellationToken ct)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        if (nowUtc - lastPrunedAtUtc < _pruneCadence)
        {
            return lastPrunedAtUtc;
        }

        _ = await _controlPlane
            .PruneProcessedUpdatesBeforeAsync(nowUtc - _processedUpdatesRetention, ct)
            .ConfigureAwait(false);
        return nowUtc;
    }

    private async Task DelaySafelyAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, _timeProvider, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful cancellation during backoff sleep.
        }
    }

    [LoggerMessage(EventId = 1101, Level = LogLevel.Information, Message = "Telegram outbound long-polling started for @{BotUsername} (zero inbound listeners).")]
    private static partial void LogPollingLoopStarted(ILogger logger, string botUsername);

    [LoggerMessage(EventId = 1102, Level = LogLevel.Information, Message = "Cleared residual Telegram webhook before starting outbound long-polling.")]
    private static partial void LogWebhookCleared(ILogger logger);

    [LoggerMessage(EventId = 1103, Level = LogLevel.Critical, Message = "Bot username returned by getMe did not match configured @{ExpectedUsername}; stopping host.")]
    private static partial void LogCriticalIdentityMismatch(ILogger logger, string expectedUsername);

    [LoggerMessage(EventId = 1104, Level = LogLevel.Critical, Message = "Telegram Private-Chat Forum Topics (HasTopicsEnabled) are disabled for @{BotUsername}; enable Topics in @BotFather.")]
    private static partial void LogCriticalTopicsDisabled(ILogger logger, string botUsername);

    [LoggerMessage(EventId = 1105, Level = LogLevel.Critical, Message = "Telegram Bot API returned 401 Unauthorized: {RedactedError}")]
    private static partial void LogUnauthorizedCircuitBreaker(ILogger logger, string redactedError);

    [LoggerMessage(EventId = 1106, Level = LogLevel.Warning, Message = "Transient Telegram polling failure #{Attempt}; backing off for {DelayMs} ms ({RedactedError}).")]
    private static partial void LogTransientPollRetry(ILogger logger, int attempt, long delayMs, string redactedError);

    [LoggerMessage(EventId = 1107, Level = LogLevel.Information, Message = "Telegram outbound long-polling stopped cleanly.")]
    private static partial void LogPollingLoopStopped(ILogger logger);

    [LoggerMessage(EventId = 1108, Level = LogLevel.Error, Message = "Background dispatch failed for Telegram update {UpdateId}: {RedactedError}")]
    private static partial void LogUpdateDispatchFailure(ILogger logger, long updateId, string redactedError);
}
