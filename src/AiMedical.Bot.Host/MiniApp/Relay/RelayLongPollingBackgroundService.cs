using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.MiniApp.Reducers;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.MiniApp.Relay;

/// <summary>
/// Outbound-only long-polling background worker connecting <c>AiMedical.Bot.Host</c> to the stateless <c>E2EE-UI-v2</c> relay,
/// enforcing <c>relayEpochId</c> mailbox re-registration (<c>F10</c>), contiguous <c>ackRelaySeq</c> advancement (<c>F8</c>),
/// and immediate <c>DELETE /v1/mailboxes/{mailboxId}</c> revocation (<c>F2</c>).
/// </summary>
internal sealed partial class RelayLongPollingBackgroundService : BackgroundService
{
    private static readonly TimeSpan _errorBackoff = TimeSpan.FromSeconds(3);

    private readonly IMiniAppRelayClient _relayClient;
    private readonly MiniAppSessionReducer _reducer;
    private readonly SqliteUiSessionRepository _uiSessionRepository;
    private readonly IControlPlaneRepository _controlPlane;
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly BotHostStartupInitializer _startupInitializer;
    private readonly IOptions<MiniAppOptions> _options;
    private readonly BotSecretRedactor _redactor;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RelayLongPollingBackgroundService> _logger;
    private readonly ContiguousRelayAckTracker _ackTracker = new();
    private long _lastObservedAllowlistRevision = -1;

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Hosted worker binding relay client, reducer, repositories, options, and redacted logger.")]
    public RelayLongPollingBackgroundService(
        IMiniAppRelayClient relayClient,
        MiniAppSessionReducer reducer,
        SqliteUiSessionRepository uiSessionRepository,
        IControlPlaneRepository controlPlane,
        SqlCipherConnectionFactory connectionFactory,
        BotHostStartupInitializer startupInitializer,
        IOptions<MiniAppOptions> options,
        BotSecretRedactor redactor,
        TimeProvider timeProvider,
        ILogger<RelayLongPollingBackgroundService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(relayClient);
        ArgumentNullException.ThrowIfNull(reducer);
        ArgumentNullException.ThrowIfNull(uiSessionRepository);
        ArgumentNullException.ThrowIfNull(controlPlane);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(startupInitializer);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(redactor);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _relayClient = relayClient;
        _reducer = reducer;
        _uiSessionRepository = uiSessionRepository;
        _controlPlane = controlPlane;
        _connectionFactory = connectionFactory;
        _startupInitializer = startupInitializer;
        _options = options;
        _redactor = redactor;
        _timeProvider = timeProvider;
        _logger = logger ?? NullLogger<RelayLongPollingBackgroundService>.Instance;
    }

    /// <summary>
    /// Gets the current contiguous acknowledged relay sequence number (exposed for deterministic unit tests).
    /// </summary>
    public long ContiguousAckSeq => _ackTracker.ContiguousAckSeq;

    /// <summary>
    /// Mints a fresh <c>ui_sessions</c> row in SQLCipher, registers its zero-PHI capability hash on the relay,
    /// and returns the ready-to-send <see cref="BotInlineButton"/> (<c>InlineKeyboardButton.WithWebApp</c>).
    /// </summary>
    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Session provisioning helper binding verified patient, thread, pinned bot, and optional FK references.")]
    public async Task<(UiSessionRecord Session, BotInlineButton WebAppButton)> ProvisionSessionAndCreateButtonAsync(
        Guid userId,
        Guid patientId,
        long telegramChatId,
        int messageThreadId,
        long authenticatingBotUserId,
        TopicPurpose topicPurpose,
        UiSurfaceSpecDto surfaceSpec,
        string buttonLabelLocalized,
        Guid? parentJobId = null,
        Guid? boundExtractionId = null,
        Guid? boundRoutineId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(surfaceSpec);
        ArgumentException.ThrowIfNullOrWhiteSpace(buttonLabelLocalized);

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        MiniAppOptions opts = _options.Value;
        TimeSpan ttl = TimeSpan.FromMinutes(Math.Clamp(opts.SessionTtlMinutes, 5, 10080));
        DateTimeOffset expiresUtc = nowUtc + ttl;

        string mailboxId = E2eeMiniAppCryptoCodec.MintMailboxId();
        string bootKeyB64 = E2eeMiniAppCryptoCodec.MintBootKeyB64();
        UiSessionStatus initialStatus = surfaceSpec.Mode == UiSurfaceMode.Collect
            ? UiSessionStatus.AwaitingSubmission
            : UiSessionStatus.Active;

        UiSessionRecord created = await _uiSessionRepository.CreateSessionAsync(
            userId,
            new CreateUiSessionRequest(
                UiSessionId: UuidV7.NewUuidV7(nowUtc),
                PatientId: patientId,
                ParentJobId: parentJobId,
                BoundExtractionId: boundExtractionId,
                BoundRoutineId: boundRoutineId,
                TelegramChatId: telegramChatId,
                MessageThreadId: messageThreadId,
                AuthenticatingBotUserId: authenticatingBotUserId,
                TopicPurpose: topicPurpose,
                Mode: surfaceSpec.Mode,
                PrimaryKind: surfaceSpec.PrimaryKind,
                MailboxId: mailboxId,
                BootKeyB64: bootKeyB64,
                SurfaceSpecJson: JsonSerializer.Serialize(surfaceSpec),
                CurrentStateJson: "{}",
                InitialStatus: initialStatus,
                CreatedAtUtc: nowUtc,
                ExpiresAtUtc: expiresUtc),
            ct).ConfigureAwait(false);

        _reducer.CacheMailboxOwner(mailboxId, userId);
        await RegisterZeroPhiMailboxOnRelayAsync(userId, created, nowUtc, ct).ConfigureAwait(false);

        string launchUrl = opts.BuildLaunchUrl(mailboxId, bootKeyB64);
        return (created, BotInlineButton.FromWebApp(buttonLabelLocalized, launchUrl));
    }

    /// <summary>
    /// Immediately revokes all <c>ui_sessions</c> for <paramref name="userId"/> in SQLCipher and issues
    /// <c>DELETE /v1/mailboxes/{mailboxId}</c> for every associated mailbox (<c>SPEC-13</c> <c>F2</c>).
    /// </summary>
    public async Task RevokeUserMailboxesImmediatelyAsync(Guid userId, CancellationToken ct)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        IReadOnlyList<string> mailboxIds = await _uiSessionRepository
            .RevokeAllUserSessionsAsync(userId, nowUtc, ct)
            .ConfigureAwait(false);

        foreach (string mailboxId in mailboxIds)
        {
            await _relayClient.DeleteMailboxAsync(mailboxId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Executes one complete synchronization and outbound long-poll cycle (used by the hosted loop and deterministic integration tests).
    /// </summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Transient item processing error must leave earlier contiguous ack intact without aborting later items.")]
    public async Task<int> RunSinglePollCycleAsync(int? waitSecondsOverride = null, CancellationToken ct = default)
    {
        await SyncAllowlistRevocationsAsync(ct).ConfigureAwait(false);

        int waitSeconds = waitSecondsOverride ?? _options.Value.PollWaitSeconds;
        RelayHostPollResponseDto poll = await _relayClient
            .PollEventsAsync(_ackTracker.ContiguousAckSeq, _ackTracker.KnownEpoch, waitSeconds, ct)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(poll.RelayEpoch) && _ackTracker.SyncEpoch(poll.RelayEpoch))
        {
            LogRelayEpochReconciled(_logger, poll.RelayEpoch);
            await ReconcileActiveMailboxesForEpochAsync(poll.RelayEpoch, ct).ConfigureAwait(false);
        }

        int completed = 0;
        foreach (RelayInboundItemDto item in poll.Items.OrderBy(static i => i.RelaySeq))
        {
            try
            {
                await _reducer.ProcessInboundItemAsync(item, ct).ConfigureAwait(false);
                _ackTracker.MarkCompleted(item.RelaySeq);
                completed++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogRelayItemFailed(_logger, item.RelaySeq, _redactor.RedactException(ex));
            }
        }

        return completed;
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Outbound relay worker backs off cleanly on transient network faults.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.Enabled)
        {
            return;
        }

        await _startupInitializer.InitializeAsync(stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _ = await RunSinglePollCycleAsync(ct: stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogRelayPollLoopWarning(_logger, _redactor.RedactException(ex));
                try
                {
                    await Task.Delay(_errorBackoff, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task SyncAllowlistRevocationsAsync(CancellationToken ct)
    {
        long currentRev = await _controlPlane.GetAllowlistRevisionAsync(ct).ConfigureAwait(false);
        if (currentRev == Interlocked.Read(ref _lastObservedAllowlistRevision))
        {
            return;
        }

        IReadOnlyList<AccountRecord> allAccounts = await _controlPlane.ListAccountsAsync(statusFilter: null, ct).ConfigureAwait(false);
        foreach (AccountRecord acc in allAccounts.Where(static a => a.Status is AccountStatus.Revoked or AccountStatus.Suspended))
        {
            await RevokeUserMailboxesImmediatelyAsync(acc.UserId, ct).ConfigureAwait(false);
        }

        Interlocked.Exchange(ref _lastObservedAllowlistRevision, currentRev);
    }

    private async Task ReconcileActiveMailboxesForEpochAsync(string relayEpoch, CancellationToken ct)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        IReadOnlyList<AccountRecord> activeAccounts = await _controlPlane
            .ListAccountsAsync(AccountStatus.Active, ct)
            .ConfigureAwait(false);

        foreach (Guid userId in activeAccounts.Select(static a => a.UserId))
        {
            if (!File.Exists(_connectionFactory.KeyManager.GetUserMedicalDatabasePath(userId)))
            {
                continue;
            }

            IReadOnlyList<UiSessionRecord> sessions = await _uiSessionRepository
                .ListActiveSessionsAsync(userId, nowUtc, ct)
                .ConfigureAwait(false);
            foreach (UiSessionRecord session in sessions)
            {
                _reducer.CacheMailboxOwner(session.MailboxId, userId);
                await RegisterZeroPhiMailboxOnRelayAsync(userId, session, nowUtc, ct).ConfigureAwait(false);
                await _uiSessionRepository
                    .UpdateLastPublishedRelayEpochAsync(userId, session.UiSessionId, relayEpoch, nowUtc, ct)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task RegisterZeroPhiMailboxOnRelayAsync(
        Guid userId,
        UiSessionRecord session,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string capSha = E2eeMiniAppCryptoCodec.DeriveClientCapabilitySha256Hex(session.MailboxId, session.BootKeyB64);
        int remainingSec = (int)Math.Clamp((session.ExpiresAtUtc - nowUtc).TotalSeconds, 60, 604800);
        string? epoch = await _relayClient
            .ProvisionMailboxAsync(session.MailboxId, new RelayProvisionMailboxRequestDto(capSha, remainingSec), ct)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(epoch))
        {
            await _uiSessionRepository
                .UpdateLastPublishedRelayEpochAsync(userId, session.UiSessionId, epoch, nowUtc, ct)
                .ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 2401, Level = LogLevel.Information, Message = "Reconciling active Mini App mailboxes for relay epoch '{RelayEpoch}'.")]
    private static partial void LogRelayEpochReconciled(ILogger logger, string relayEpoch);

    [LoggerMessage(EventId = 2402, Level = LogLevel.Warning, Message = "Relay inbound item {RelaySeq} encountered transient error (contiguous ack held behind item): {RedactedError}")]
    private static partial void LogRelayItemFailed(ILogger logger, long relaySeq, string redactedError);

    [LoggerMessage(EventId = 2403, Level = LogLevel.Warning, Message = "Outbound Mini App relay poll loop transient error: {RedactedError}")]
    private static partial void LogRelayPollLoopWarning(ILogger logger, string redactedError);
}
