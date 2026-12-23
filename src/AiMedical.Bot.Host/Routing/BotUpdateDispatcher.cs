using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Jobs;
using AiMedical.Bot.Host.MiniApp.Reducers;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Catalog;
using AiMedical.Storage.Charts;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Core Telegram update dispatcher enforcing non-private silent drops + leaked-token burning,
/// zero-oracle allowlist gating, idempotent <c>processed_updates</c> deduplication, two-lane elicitation fast-path,
/// per-chat <see cref="SemaphoreSlim"/> (<c>1, 1</c>) serialization, and single-private-chat medical consultation routing.
/// </summary>
internal sealed partial class BotUpdateDispatcher : IBotUpdateDispatcher, IDisposable
{
    private readonly ITelegramBotTransport _transport;
    private readonly IControlPlaneRepository _controlPlane;
    private readonly SqliteMedicalVaultRepository _medicalVault;
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly IEncryptedBlobStore _blobStore;
    private readonly IClinicalConversationEngine _clinicalOrchestrator;
    private readonly TimeProvider _timeProvider;
    private readonly ILoincRxNormCatalog _catalog;
    private readonly IClinicalChartRenderer _clinicalChartRenderer;
    private readonly LanguageMirroringService _languageMirroring;
    private readonly BotSecretRedactor _secretRedactor;
    private readonly ILogger<BotUpdateDispatcher> _logger;
    private readonly KeyedChatTurnGate _chatIngressGate = new();
    private readonly KeyedChatTurnGate _chatTurnGate = new();
    private readonly PendingElicitationCoordinator _elicitationCoordinator;
    private readonly DraftGenerationCoordinator _draftCoordinator;
    private readonly AsyncLocal<ITelegramBotTransport?> _activeTransportOverride = new();
    private readonly BotSessionStateStore _stateStore = new();
    private readonly DeterministicPdfExtractor _pdfExtractor;
    private readonly SqliteBackgroundJobRepository _jobRepository;
    private readonly SqliteUiSessionRepository _uiSessionRepository;
    private readonly MiniAppSessionReducer _miniAppReducer;
    private readonly MiniAppOptions _miniAppOptions;

    private ITelegramBotTransport ActiveTransport => _activeTransportOverride.Value ?? _transport;

    /// <summary>
    /// Initializes a new instance of the <see cref="BotUpdateDispatcher"/> class.
    /// </summary>
    /// <param name="transport">Telegram bot transport port.</param>
    /// <param name="controlPlane">SQLCipher control-plane repository.</param>
    /// <param name="medicalVault">Per-user SQLCipher medical vault repository.</param>
    /// <param name="connectionFactory">SQLCipher connection factory.</param>
    /// <param name="blobStore">Per-user AES-256-GCM encrypted blob store.</param>
    /// <param name="clinicalOrchestrator">Clinical specialist harness orchestrator.</param>
    /// <param name="timeProvider">Optional deterministic clock source (defaults to <see cref="TimeProvider.System"/>).</param>
    /// <param name="catalog">Optional local LOINC/RxNorm catalog.</param>
    /// <param name="clinicalChartRenderer">Optional in-memory clinical PNG chart renderer.</param>
    /// <param name="languageMirroring">Optional locale detector and mirroring service.</param>
    /// <param name="secretRedactor">Optional secret redactor.</param>
    /// <param name="logger">Optional PHI-safe logger.</param>
    /// <param name="miniAppOptions">Optional static Mini App configuration.</param>
    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Composition-root dispatcher binding transport, repositories, orchestrator, and optional deterministic chart/ontology ports.")]
    public BotUpdateDispatcher(
        ITelegramBotTransport transport,
        IControlPlaneRepository controlPlane,
        SqliteMedicalVaultRepository medicalVault,
        SqlCipherConnectionFactory connectionFactory,
        IEncryptedBlobStore blobStore,
        IClinicalConversationEngine clinicalOrchestrator,
        TimeProvider? timeProvider = null,
        ILoincRxNormCatalog? catalog = null,
        IClinicalChartRenderer? clinicalChartRenderer = null,
        LanguageMirroringService? languageMirroring = null,
        BotSecretRedactor? secretRedactor = null,
        ILogger<BotUpdateDispatcher>? logger = null,
        IOptions<MiniAppOptions>? miniAppOptions = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(controlPlane);
        ArgumentNullException.ThrowIfNull(medicalVault);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(blobStore);
        ArgumentNullException.ThrowIfNull(clinicalOrchestrator);

        _transport = transport;
        _controlPlane = controlPlane;
        _medicalVault = medicalVault;
        _connectionFactory = connectionFactory;
        _blobStore = blobStore;
        _clinicalOrchestrator = clinicalOrchestrator;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _catalog = catalog ?? new EmbeddedLoincRxNormCatalog();
        _clinicalChartRenderer = clinicalChartRenderer ?? new InMemoryClinicalChartRenderer();
        _languageMirroring = languageMirroring ?? new LanguageMirroringService();
        _secretRedactor = secretRedactor ?? new BotSecretRedactor();
        _logger = logger ?? NullLogger<BotUpdateDispatcher>.Instance;
        _elicitationCoordinator = new PendingElicitationCoordinator(_timeProvider);
        _draftCoordinator = new DraftGenerationCoordinator(_timeProvider);
        _pdfExtractor = new DeterministicPdfExtractor(_catalog, _timeProvider);
        _jobRepository = new SqliteBackgroundJobRepository(_connectionFactory, _controlPlane, _timeProvider);
        _uiSessionRepository = new SqliteUiSessionRepository(_connectionFactory, _controlPlane, _timeProvider);
        _miniAppReducer = new MiniAppSessionReducer(
            _controlPlane,
            _uiSessionRepository,
            _jobRepository,
            _connectionFactory,
            new AiMedical.Harness.Security.LlmPromptPiiScrubber(),
            _timeProvider);
        _miniAppOptions = miniAppOptions?.Value ?? new MiniAppOptions();
    }

    /// <inheritdoc />
    public Task DispatchUpdateAsync(BotInboundUpdate update, CancellationToken ct = default) =>
        DispatchUpdateAsync(update, transportOverride: null, ct);

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Per-update fault boundary logs redacted diagnostics without crashing the long-polling background worker.")]
    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Turn-gate WaitAsync is synchronously enqueued inside _chatIngressGate before releasing the ingress lock so FIFO turn ordering is preserved without blocking elicitation fast-path answers.")]
    public async Task DispatchUpdateAsync(
        BotInboundUpdate update,
        ITelegramBotTransport? transportOverride,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        ITelegramBotTransport? previousTransport = _activeTransportOverride.Value;
        _activeTransportOverride.Value = transportOverride;
        TelemetryPersistenceScope telemetryScope = AiMedicalTelemetry.BeginPersistenceScope(_controlPlane, _timeProvider);

        await using (telemetryScope.ConfigureAwait(false))
        {
            try
            {
                if (update.StoppedGeneration is { } stopped)
                {
                    AiMedicalTelemetry.RecordTelegramUpdate("stopped_generation", "stopped");
                    _ = _draftCoordinator.TryStopGeneration(stopped.ChatId, stopped.MessageThreadId, stopped.DraftId);
                    await CancelActiveJobsForStoppedDraftAsync(stopped.ChatId, stopped.MessageThreadId, nowUtc, ct).ConfigureAwait(false);
                    return;
                }

                QueuedChatTurn? queuedTurn = await EvaluateIngressAndEnqueueTurnAsync(update, nowUtc, ct).ConfigureAwait(false);
                if (queuedTurn is null)
                {
                    return;
                }

                if (queuedTurn.Value.PdfWork is { } pdf)
                {
                    await ExecutePdfTurnAsync(update, queuedTurn.Value, pdf, ct).ConfigureAwait(false);
                }
                else
                {
                    await ExecuteQueuedTurnWithTelemetryAsync(update.UpdateId, queuedTurn.Value, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogUpdateHandlingFailure(_logger, update.UpdateId, ex.GetType().Name, _secretRedactor.RedactException(ex));
                throw;
            }
            finally
            {
                _activeTransportOverride.Value = previousTransport;
            }
        }
    }

    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Turn-gate WaitAsync is synchronously enqueued inside _chatIngressGate before releasing the ingress lock.")]
    private async Task ExecuteQueuedTurnWithTelemetryAsync(
        long updateId,
        QueuedChatTurn queuedTurn,
        CancellationToken ct)
    {
        long waitStartTs = _timeProvider.GetTimestamp();
        IAsyncDisposable turnLease;
        try
        {
            turnLease = await queuedTurn.TurnLeaseTask.ConfigureAwait(false);
            AiMedicalTelemetry.RecordTurnGateWait(_timeProvider.GetElapsedTime(waitStartTs).TotalMilliseconds, "acquired");
        }
        catch (OperationCanceledException)
        {
            AiMedicalTelemetry.RecordTurnGateWait(_timeProvider.GetElapsedTime(waitStartTs).TotalMilliseconds, "canceled");
            throw;
        }

        double gateWaitMs = _timeProvider.GetElapsedTime(waitStartTs).TotalMilliseconds;
        await using (turnLease.ConfigureAwait(false))
        {
            using Activity? activity = AiMedicalTelemetry.ActivitySource.StartActivity("aimed.telegram.turn");
            _ = activity?.SetTag("aimed.turn.kind", queuedTurn.TurnKind);
            LogTurnStarted(_logger, updateId, queuedTurn.TurnKind, gateWaitMs);

            long turnStartTs = _timeProvider.GetTimestamp();
            string outcome = "succeeded";
            try
            {
                await queuedTurn.TurnAction(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                outcome = "canceled";
                _ = activity?.SetStatus(ActivityStatusCode.Error, "canceled");
                throw;
            }
            catch (Exception ex)
            {
                outcome = "failed";
                _ = activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                throw;
            }
            finally
            {
                double durationMs = _timeProvider.GetElapsedTime(turnStartTs).TotalMilliseconds;
                _ = activity?.SetTag("aimed.turn.outcome", outcome);
                AiMedicalTelemetry.RecordTurnDuration(queuedTurn.TurnKind, outcome, durationMs);
                LogTurnFinished(_logger, updateId, queuedTurn.TurnKind, outcome, durationMs);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _draftCoordinator.Dispose();
        _elicitationCoordinator.CancelAll();
        _chatIngressGate.Dispose();
        _chatTurnGate.Dispose();
    }

    private async Task<QueuedChatTurn?> EvaluateIngressAndEnqueueTurnAsync(
        BotInboundUpdate update,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string updateKind = ClassifyInboundUpdateKind(update);
        IAsyncDisposable ingressLease = await _chatIngressGate.AcquireAsync(update.ChatId, ct).ConfigureAwait(false);
        await using (ingressLease.ConfigureAwait(false))
        {
            if (!await _controlPlane.TryRecordProcessedUpdateAsync(update.UpdateId, update.ChatId, nowUtc, ct).ConfigureAwait(false))
            {
                AiMedicalTelemetry.RecordTelegramUpdate(updateKind, "duplicate");
                LogDuplicateUpdateSkipped(_logger, update.UpdateId);
                return null;
            }

            if (!update.IsPrivateChat)
            {
                AiMedicalTelemetry.RecordTelegramUpdate(updateKind, "dropped_non_private");
                await HandleNonPrivateUpdateSilentlyAsync(update, nowUtc, ct).ConfigureAwait(false);
                return null;
            }

            if (update.IsSenderBot || update.HasSenderChat || update.SenderUserId is not long senderUserId || senderUserId <= 0 || update.ChatId <= 0)
            {
                AiMedicalTelemetry.RecordTelegramUpdate(updateKind, "dropped_unauthorized");
                _ = await AppendUnauthorizedDropAuditAsync(update, nowUtc, ct).ConfigureAwait(false);
                return null;
            }

            return await EvaluateBoundOrInviteTurnAsync(update, updateKind, senderUserId, nowUtc, ct).ConfigureAwait(false);
        }
    }

    private async Task<QueuedChatTurn?> EvaluateBoundOrInviteTurnAsync(
        BotInboundUpdate update,
        string updateKind,
        long senderUserId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        (TelegramBindingRecord Binding, AccountRecord Account)? bound =
            await _controlPlane.GetActiveBindingAsync(senderUserId, update.ChatId, ct).ConfigureAwait(false);

        if (bound is null)
        {
            QueuedChatTurn? inviteTurn = await TryEnqueueUnboundInviteTurnAsync(update, senderUserId, nowUtc, ct).ConfigureAwait(false);
            AiMedicalTelemetry.RecordTelegramUpdate(updateKind, inviteTurn is null ? "dropped_unauthorized" : "invite_onboarding");
            return inviteTurn;
        }

        AccountRecord account = bound.Value.Account;
        if (account.Status is AccountStatus.Suspended or AccountStatus.Revoked)
        {
            AiMedicalTelemetry.RecordTelegramUpdate(updateKind, "dropped_unauthorized");
            _ = await AppendUnauthorizedDropAuditAsync(update, nowUtc, ct, account.UserId).ConfigureAwait(false);
            return null;
        }

        if (await _elicitationCoordinator.TryResolveFastPathAsync(update, ActiveTransport, ct).ConfigureAwait(false))
        {
            AiMedicalTelemetry.RecordTelegramUpdate(updateKind, "elicitation_fast_path");
            return null;
        }

        AiMedicalTelemetry.RecordTelegramUpdate(updateKind, "dispatched");
        return CreateQueuedAuthorizedTurn(update, updateKind, senderUserId, account, nowUtc, ct);
    }

    private static string ClassifyInboundUpdateKind(BotInboundUpdate update)
    {
        if (!string.IsNullOrWhiteSpace(update.CallbackData))
        {
            return "callback";
        }

        if (update.DocumentAttachment is not null)
        {
            return "document";
        }

        if (update.WebAppDataJson is not null)
        {
            return "web_app_data";
        }

        return "message";
    }

    private QueuedChatTurn CreateQueuedAuthorizedTurn(
        BotInboundUpdate update,
        string updateKind,
        long senderUserId,
        AccountRecord account,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        PdfTurn? pdfWork = TrackPdfTurn(update, account);
        Task<IAsyncDisposable> leaseTask = _chatTurnGate.AcquireAsync(update.ChatId, ct).AsTask();
        return new QueuedChatTurn(
            updateKind,
            leaseTask,
            token => ExecuteAuthorizedTurnWithErrorBoundaryAsync(update, senderUserId, account, nowUtc, token),
            pdfWork);
    }

    private async Task<QueuedChatTurn?> TryEnqueueUnboundInviteTurnAsync(
        BotInboundUpdate update,
        long senderUserId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string? validStartToken = await ValidateUnboundStartInviteIngressAsync(update, senderUserId, nowUtc, ct)
            .ConfigureAwait(false);
        if (validStartToken is null)
        {
            return null;
        }

        Task<IAsyncDisposable> turnLeaseTask = _chatTurnGate.AcquireAsync(update.ChatId, ct).AsTask();
        return new QueuedChatTurn(
            "onboarding",
            turnLeaseTask,
            token => RedeemStartTokenAndBeginOnboardingAsync(update, senderUserId, validStartToken, nowUtc, token));
    }

    private readonly record struct QueuedChatTurn(
        string TurnKind,
        Task<IAsyncDisposable> TurnLeaseTask,
        Func<CancellationToken, Task> TurnAction,
        PdfTurn? PdfWork = null);

    private async Task HandleNonPrivateUpdateSilentlyAsync(
        BotInboundUpdate update,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (TryExtractLeakedGroupToken(update.Text, out string? candidateToken) && !string.IsNullOrWhiteSpace(candidateToken))
        {
            ReadOnlyMemory<byte> tokenSha256 = InviteTokenGenerator.ComputeSha256Digest(candidateToken);
            bool burned = await _controlPlane.RevokeGroupLeakedTokenAsync(
                tokenSha256,
                update.SenderUserId,
                update.ChatId,
                nowUtc,
                ct).ConfigureAwait(false);

            if (burned)
            {
                LogGroupLeakedTokenBurned(_logger, update.UpdateId);
                return;
            }
        }

        _ = await AppendUnauthorizedDropAuditAsync(update, nowUtc, ct).ConfigureAwait(false);
    }

    private async Task<string?> ValidateUnboundStartInviteIngressAsync(
        BotInboundUpdate update,
        long senderUserId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!TryExtractStartToken(update.Text, out string? candidateToken) || string.IsNullOrWhiteSpace(candidateToken))
        {
            _ = await AppendUnauthorizedDropAuditAsync(update, nowUtc, ct).ConfigureAwait(false);
            return null;
        }

        if (!_stateStore.IsInviteAttemptAllowed(senderUserId, nowUtc) || !InviteTokenGenerator.IsWellFormedToken(candidateToken))
        {
            _stateStore.RecordFailedInviteAttempt(senderUserId, nowUtc);
            _ = await _controlPlane.AppendSecurityAuditEventAsync(
                new NewSecurityAuditEvent(
                    OccurredAtUtc: nowUtc,
                    EventType: SecurityAuditEventType.InviteRejected,
                    Outcome: SecurityAuditOutcome.Denied,
                    ActorKind: SecurityAuditActorKind.TelegramUser,
                    TelegramUserId: senderUserId,
                    TelegramChatId: update.ChatId,
                    MessageThreadId: update.MessageThreadId),
                ct).ConfigureAwait(false);
            return null;
        }

        return candidateToken;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Authorized turn boundary logs redacted diagnostics and sends a calm non-PHI error message instead of leaving the user in silence.")]
    private async Task ExecuteAuthorizedTurnWithErrorBoundaryAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord latestAccountSnapshot,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        AccountRecord account = await _controlPlane.GetAccountByIdAsync(latestAccountSnapshot.UserId, ct).ConfigureAwait(false)
            ?? latestAccountSnapshot;

        if (account.Status is AccountStatus.Suspended or AccountStatus.Revoked)
        {
            await AppendUnauthorizedDropAuditAsync(update, nowUtc, ct, account.UserId).ConfigureAwait(false);
            return;
        }

        (string detectedLocale, string? explicitLanguageToPersist) = ResolveTurnLocaleAndPersistenceCue(update, account.PreferredLanguageTag);
        try
        {
            await DispatchAuthorizedTurnCoreAsync(update, senderUserId, account, detectedLocale, explicitLanguageToPersist, nowUtc, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogUpdateHandlingFailure(_logger, update.UpdateId, ex.GetType().Name, _secretRedactor.RedactException(ex));
            await TrySendAuthorizedTurnErrorReplyAsync(update, detectedLocale, ct).ConfigureAwait(false);
        }
    }

    private async Task DispatchAuthorizedTurnCoreAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        string detectedLocale,
        string? explicitLanguageToPersist,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (account.Status == AccountStatus.PendingOnboarding)
        {
            (AccountRecord activatedAccount, bool shouldContinueDispatch) =
                await AutoCompletePendingOnboardingAccountAsync(update, account, detectedLocale, nowUtc, ct).ConfigureAwait(false);
            if (!shouldContinueDispatch)
            {
                return;
            }

            account = activatedAccount;
        }

        if (!string.IsNullOrWhiteSpace(update.CallbackData))
        {
            await DispatchCallbackQueryAsync(update, senderUserId, account, detectedLocale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        string trimmedText = update.Text?.Trim() ?? string.Empty;
        if (explicitLanguageToPersist is not null
            && !HasActiveWizardForThread(update.ChatId, update.MessageThreadId)
            && !string.Equals(account.PreferredLanguageTag, explicitLanguageToPersist, StringComparison.Ordinal))
        {
            account = await _controlPlane
                .UpdateAccountPreferredLanguageAsync(account.UserId, explicitLanguageToPersist, nowUtc, ct)
                .ConfigureAwait(false);
        }

        if (await TryDispatchGlobalCommandOrWizardAsync(update, account, detectedLocale, trimmedText, nowUtc, ct).ConfigureAwait(false))
        {
            return;
        }

        (PatientProfile activePatient, TopicPatientRouteRecord effectiveRoute) = await ResolveActiveSingleChatPatientAsync(
            update, account, nowUtc, ct).ConfigureAwait(false);

        await DispatchSingleChatClinicalTurnAsync(
            update, senderUserId, account, activePatient, effectiveRoute, detectedLocale, trimmedText, nowUtc, ct)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort user error notification must never throw if Telegram transport is transiently unavailable.")]
    private async Task TrySendAuthorizedTurnErrorReplyAsync(
        BotInboundUpdate update,
        string locale,
        CancellationToken ct)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
            {
                await ActiveTransport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ignore best-effort callback acknowledgement failure.
        }

        try
        {
            _ = await ActiveTransport.SendTextMessageAsync(
                chatId: update.ChatId,
                messageThreadId: update.MessageThreadId,
                text: BotLocalizedTextCatalog.TurnProcessingErrorMessage(locale),
                protectContent: true,
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ignore secondary transport failure after primary error has already been logged.
        }
    }

    private async Task<bool> TryDispatchGlobalCommandOrWizardAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string detectedLocale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (IsCommandMatch(trimmedText, "/cancel") || BotNaturalIntentRouter.IsCancellation(trimmedText))
        {
            await HandleCancelCommandAsync(update, account.UserId, detectedLocale, ct).ConfigureAwait(false);
            return true;
        }

        if (await TryHandleActiveThreadWizardReplyAsync(update, account, detectedLocale, trimmedText, nowUtc, ct).ConfigureAwait(false))
        {
            return true;
        }

        if (IsCommandMatch(trimmedText, "/help"))
        {
            await HandleHelpCommandAsync(update, detectedLocale, ct).ConfigureAwait(false);
            return true;
        }

        if (IsCommandMatch(trimmedText, "/patients"))
        {
            await HandlePatientsListCommandAsync(update, account, detectedLocale, nowUtc, ct).ConfigureAwait(false);
            return true;
        }

        if (StartsWithCommand(trimmedText, "/dependant"))
        {
            await HandleDependantCommandAsync(update, account, detectedLocale, trimmedText, nowUtc, ct).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private async Task DispatchSingleChatClinicalTurnAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        TopicPatientRouteRecord activeRoute,
        string detectedLocale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (update.WebAppDataJson is not null)
        {
            await HandleInboundWebAppDataAsync(
                update, senderUserId, account, activePatient, TopicPurpose.Clinical, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        if (IsCommandMatch(trimmedText, "/whoami") || IsCommandMatch(trimmedText, "/start"))
        {
            await SendWhoAmICardAsync(update.ChatId, update.MessageThreadId, account, activePatient, detectedLocale, ct)
                .ConfigureAwait(false);
            return;
        }

        if (await TryHandleNaturalExtractionDecisionAsync(update, account, activePatient, detectedLocale, trimmedText, nowUtc, ct).ConfigureAwait(false))
        {
            return;
        }

        await HandleClinicalTopicTurnAsync(
            update, senderUserId, account, activePatient, activeRoute, SpecialistPersonaKind.GeneralPhysician, detectedLocale, trimmedText, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private async Task<bool> TryHandleNaturalExtractionDecisionAsync(
        BotInboundUpdate update,
        AccountRecord account,
        PatientProfile patient,
        string locale,
        string text,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        bool confirm = BotNaturalIntentRouter.IsExtractionConfirmation(text);
        bool discard = BotNaturalIntentRouter.IsExtractionRejection(text);
        if (!confirm && !discard)
        {
            return false;
        }

        SqliteExtractionStagingRepository repo = new(_connectionFactory, _timeProvider);
        StagedExtractionDraftRecord? draft = await repo.GetLatestPendingDraftAsync(
            account.UserId,
            account.VaultKdfSalt,
            patient.PatientId,
            ct).ConfigureAwait(false);
        if (draft is null)
        {
            return false;
        }

        await ProcessExtractionDecisionAsync(
            update,
            account,
            patient,
            locale,
            discard,
            draft.ExtractionId,
            nowUtc,
            ct).ConfigureAwait(false);
        return true;
    }

    private async Task DispatchCallbackQueryAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        string data = update.CallbackData!;

        if (data.StartsWith("pat:sel:", StringComparison.Ordinal))
        {
            await HandleSelectPatientCallbackAsync(update, account, detectedLocale, data, ct).ConfigureAwait(false);
            return;
        }

        if (data.StartsWith("dep:", StringComparison.Ordinal))
        {
            await HandleDependantWizardCallbackAsync(update, account, detectedLocale, data, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (data.StartsWith("qdoc:", StringComparison.Ordinal))
        {
            await HandleQuarantinedDocumentCallbackAsync(update, senderUserId, account, detectedLocale, data, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (data.StartsWith("hitl:", StringComparison.Ordinal))
        {
            await HandleHitlExtractionCallbackAsync(update, account, detectedLocale, data, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (data.StartsWith("chart:", StringComparison.Ordinal))
        {
            await HandleClinicalChartCallbackAsync(update, account, detectedLocale, data, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }
    }

    private async Task HandleCancelCommandAsync(BotInboundUpdate update, Guid userId, string locale, CancellationToken ct)
    {
        _stateStore.ClearAllWizardsForThread(update.ChatId, update.MessageThreadId);
        _ = _elicitationCoordinator.CancelForThread(update.ChatId, update.MessageThreadId);
        _ = await _jobRepository.CancelActiveJobsInThreadAsync(
            userId,
            update.ChatId,
            update.MessageThreadId,
            _timeProvider.GetUtcNow(),
            ct).ConfigureAwait(false);

        string message = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Активный запрос отменён.",
            LanguageMirroringService.CzechLocale => "Aktivní dotaz byl zrušen.",
            _ => "Active prompt cancelled.",
        };

        _ = await _transport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, message, ct: ct).ConfigureAwait(false);
    }

    private sealed class TypingIndicatorLease : IAsyncDisposable
    {
        private static readonly TimeSpan _pulseInterval = TimeSpan.FromSeconds(4);
        private readonly CancellationTokenSource _pulseCts;
        private readonly Task _pulseLoopTask;

        public TypingIndicatorLease(
            ITelegramBotTransport transport,
            TimeProvider timeProvider,
            long chatId,
            int messageThreadId,
            CancellationToken outerCt)
        {
            _pulseCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
            _pulseLoopTask = RunPulseLoopAsync(transport, timeProvider, chatId, messageThreadId, _pulseCts.Token);
        }

        [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Awaits owned background typing pulse task after signalling cancellation.")]
        public async ValueTask DisposeAsync()
        {
            await _pulseCts.CancelAsync().ConfigureAwait(false);
            try
            {
                await _pulseLoopTask.ConfigureAwait(false);
            }
            finally
            {
                _pulseCts.Dispose();
            }
        }

        private static async Task RunPulseLoopAsync(
            ITelegramBotTransport transport,
            TimeProvider timeProvider,
            long chatId,
            int messageThreadId,
            CancellationToken pulseToken)
        {
            try
            {
                while (!pulseToken.IsCancellationRequested)
                {
                    await transport.SendChatActionAsync(chatId, messageThreadId, pulseToken).ConfigureAwait(false);
                    await Task.Delay(_pulseInterval, timeProvider, pulseToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when the turn completes and cancels the typing pulse lease.
            }
        }
    }

    private bool HasActiveWizardForThread(long chatId, int messageThreadId) =>
        _stateStore.TryGetDependantWizard(chatId, messageThreadId) is not null;

    private async Task<IReadOnlySet<string>> ResolveKnownPatientNamesAsync(
        Guid userId,
        PatientProfile activePatient,
        CancellationToken ct)
    {
        IReadOnlyList<PatientProfile> household = await _medicalVault
            .ListHouseholdPatientsAsync(userId, includeArchived: false, ct)
            .ConfigureAwait(false);
        IEnumerable<string> names = household
            .Append(activePatient)
            .SelectMany(AiMedical.Harness.Security.LlmPromptPiiScrubber.ExtractKnownPatientNames);
        return AiMedical.Harness.Security.LlmPromptPiiScrubber.ExpandKnownPatientNames(names);
    }

    private static string FormatGenerationStoppedNotice(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Генерация остановлена по вашему запросу.",
            LanguageMirroringService.CzechLocale => "Generování odpovědi bylo na vaši žádost zastaveno.",
            _ => "Response generation stopped as requested.",
        };

    private (string DetectedLocale, string? ExplicitLanguageCue) ResolveTurnLocaleAndPersistenceCue(
        BotInboundUpdate update,
        string accountPreferredLocale)
    {
        string fallback = !string.IsNullOrWhiteSpace(accountPreferredLocale)
            ? LanguageMirroringService.NormalizeLocale(accountPreferredLocale)
            : LanguageMirroringService.NormalizeLocale(update.SenderLanguageCode);

        if (string.IsNullOrWhiteSpace(update.Text))
        {
            return (fallback, null);
        }

        string trimmed = update.Text.TrimStart();
        if (trimmed.StartsWith('/'))
        {
            string? argsOnly = StripLeadingSlashCommand(trimmed);
            string cmdLocale = string.IsNullOrWhiteSpace(argsOnly)
                ? fallback
                : _languageMirroring.DetectUserTurnLocale(argsOnly, fallback);
            return (cmdLocale, null);
        }

        string? senderHint = string.Equals(fallback, LanguageMirroringService.EnglishLocale, StringComparison.Ordinal)
            ? update.SenderLanguageCode
            : fallback;

        if (LanguageMirroringService.TryDetectExplicitTurnLocale(trimmed, out string explicitLocale, senderHint))
        {
            return (explicitLocale, explicitLocale);
        }

        return (_languageMirroring.DetectUserTurnLocale(trimmed, fallback), null);
    }

    private static string? StripLeadingSlashCommand(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim();
        int spaceIdx = trimmed.IndexOf(' ', StringComparison.Ordinal);
        return spaceIdx < 0 ? null : trimmed[(spaceIdx + 1)..].Trim();
    }

    private Task<long> AppendUnauthorizedDropAuditAsync(
        BotInboundUpdate update,
        DateTimeOffset nowUtc,
        CancellationToken ct,
        Guid? userId = null) =>
        _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.UnauthorizedUpdateDropped,
                Outcome: SecurityAuditOutcome.Denied,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: userId,
                TelegramUserId: update.SenderUserId,
                TelegramChatId: update.ChatId,
                MessageThreadId: update.MessageThreadId),
            ct);

    internal static bool TryExtractStartToken(string? text, out string? token)
    {
        token = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        Match match = StartTokenCommandRegex().Match(text.Trim());
        if (!match.Success)
        {
            return false;
        }

        token = match.Groups["token"].Value.Trim();
        return token.Length > 0;
    }

    private static bool IsCommandMatch(string trimmedText, string command)
    {
        if (!trimmedText.StartsWith(command, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (trimmedText.Length == command.Length)
        {
            return true;
        }

        char next = trimmedText[command.Length];
        if (next == '@')
        {
            int space = trimmedText.IndexOf(' ', command.Length);
            return space < 0;
        }

        return false;
    }

    private static bool StartsWithCommand(string trimmedText, string command)
    {
        if (!trimmedText.StartsWith(command, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (trimmedText.Length == command.Length)
        {
            return true;
        }

        char next = trimmedText[command.Length];
        return char.IsWhiteSpace(next) || next == '@';
    }

    private static string ExtractCommandArguments(string trimmedText, string command)
    {
        if (!StartsWithCommand(trimmedText, command))
        {
            return string.Empty;
        }

        int spaceIdx = trimmedText.IndexOf(' ', StringComparison.Ordinal);
        return spaceIdx < 0 ? string.Empty : trimmedText[(spaceIdx + 1)..].Trim();
    }

    internal static bool TryExtractLeakedGroupToken(string? text, out string? token)
    {
        if (TryExtractStartToken(text, out token))
        {
            return true;
        }

        token = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        Match embedded = EmbeddedGroupStartTokenRegex().Match(text);
        if (!embedded.Success)
        {
            return false;
        }

        token = embedded.Groups["token"].Value.Trim();
        return token.Length > 0;
    }

    [GeneratedRegex(@"^/start(?:@[A-Za-z0-9_]+)?\s+(?<token>\S+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StartTokenCommandRegex();

    [GeneratedRegex(@"(?:/start(?:@[A-Za-z0-9_]+)?\s+|[?&]start=)(?<token>[A-Za-z0-9_-]{10,64})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmbeddedGroupStartTokenRegex();

    [LoggerMessage(EventId = 2101, Level = LogLevel.Debug, Message = "Skipped duplicate Telegram update {UpdateId}.")]
    private static partial void LogDuplicateUpdateSkipped(ILogger logger, long updateId);

    [LoggerMessage(EventId = 2102, Level = LogLevel.Warning, Message = "Silently burned group-leaked onboarding invite from non-private update {UpdateId}.")]
    private static partial void LogGroupLeakedTokenBurned(ILogger logger, long updateId);

    [LoggerMessage(EventId = 2103, Level = LogLevel.Error, Message = "Failed processing Telegram update {UpdateId} ({ExceptionType}): {RedactedSummary}")]
    private static partial void LogUpdateHandlingFailure(ILogger logger, long updateId, string exceptionType, string redactedSummary);

    [LoggerMessage(EventId = 2104, Level = LogLevel.Information, Message = "Telegram turn started for update {UpdateId} (kind='{TurnKind}', gateWaitMs={GateWaitMs:0.0}).")]
    private static partial void LogTurnStarted(ILogger logger, long updateId, string turnKind, double gateWaitMs);

    [LoggerMessage(EventId = 2105, Level = LogLevel.Information, Message = "Telegram turn finished for update {UpdateId} (kind='{TurnKind}', outcome='{Outcome}', durationMs={DurationMs:0.0}).")]
    private static partial void LogTurnFinished(ILogger logger, long updateId, string turnKind, string outcome, double durationMs);

    [LoggerMessage(EventId = 2106, Level = LogLevel.Information, Message = "Document ingestion completed via route '{Route}' (mime='{MimeType}', identityBranch='{IdentityBranch}', extractedItems={ExtractedCount}, durationMs={DurationMs:0.0}).")]
    private static partial void LogDocumentIngestionCompleted(
        ILogger logger,
        string route,
        string mimeType,
        string identityBranch,
        int extractedCount,
        double durationMs);
}
