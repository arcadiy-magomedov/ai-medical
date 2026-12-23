using System.Diagnostics.CodeAnalysis;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiMedical.Bot.Host.Jobs;

/// <summary>
/// Hosted background worker sweeping <c>control.db.inbound_update_inbox</c> and <c>medical.db.background_jobs</c>
/// to recover interrupted turns, expired worker leases, and staged <c>ready_to_deliver</c> outboxes (<c>SPEC-11</c> Part C).
/// </summary>
internal sealed partial class DurableJobRecoveryService : BackgroundService
{
    private static readonly TimeSpan _sweepInterval = TimeSpan.FromSeconds(15);

    private readonly IBotUpdateDispatcher _dispatcher;
    private readonly BotHostStartupInitializer _startupInitializer;
    private readonly BotSecretRedactor _redactor;
    private readonly ILogger<DurableJobRecoveryService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DurableJobRecoveryService"/> class.
    /// </summary>
    /// <param name="dispatcher">Bot update dispatcher owning durable job recovery.</param>
    /// <param name="startupInitializer">Idempotent startup schema initializer.</param>
    /// <param name="redactor">Secret redactor for diagnostic logs.</param>
    /// <param name="logger">Optional PHI-safe logger.</param>
    public DurableJobRecoveryService(
        IBotUpdateDispatcher dispatcher,
        BotHostStartupInitializer startupInitializer,
        BotSecretRedactor redactor,
        ILogger<DurableJobRecoveryService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(startupInitializer);
        ArgumentNullException.ThrowIfNull(redactor);

        _dispatcher = dispatcher;
        _startupInitializer = startupInitializer;
        _redactor = redactor;
        _logger = logger ?? NullLogger<DurableJobRecoveryService>.Instance;
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Background recovery sweep must survive transient vault contention.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_dispatcher is not BotUpdateDispatcher concreteDispatcher)
        {
            return;
        }

        await _startupInitializer.InitializeAsync(stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int recovered = await concreteDispatcher.RecoverPendingInboxAndJobsAsync(stoppingToken).ConfigureAwait(false);
                if (recovered > 0)
                {
                    LogJobsRecovered(_logger, recovered);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogSweepFailure(_logger, _redactor.RedactException(ex));
            }

            try
            {
                await concreteDispatcher.WaitForJobOrSweepAsync(_sweepInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    [LoggerMessage(EventId = 2201, Level = LogLevel.Information, Message = "Durable job recovery sweep processed {RecoveredCount} pending inbox/outbox item(s).")]
    private static partial void LogJobsRecovered(ILogger logger, int recoveredCount);

    [LoggerMessage(EventId = 2202, Level = LogLevel.Warning, Message = "Durable job recovery sweep encountered transient error: {RedactedError}")]
    private static partial void LogSweepFailure(ILogger logger, string redactedError);
}
