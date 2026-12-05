using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using AiMedical.Bot.Host.Jobs;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Training;
using AiMedical.Storage.Repositories;
using Microsoft.Extensions.Logging;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private const string DefaultWorkerLeaseOwner = "dispatcher-worker";
    private static readonly TimeSpan _jobLeaseDuration = TimeSpan.FromMinutes(6);

    /// <summary>
    /// Replays any interrupted <c>control.db.inbound_update_inbox</c> envelopes and resumes pending/undelivered
    /// <c>medical.db.background_jobs</c> across all active accounts on startup or recovery sweep (<c>SPEC-11</c> H5, H13–H15).
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Total number of recovered or finalized jobs.</returns>
    public async Task<int> RecoverPendingInboxAndJobsAsync(CancellationToken ct)
    {
        int processed = 0;
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();

        IReadOnlyList<InboundUpdateInboxRecord> pendingInbox = await _controlPlane
            .ListPendingInboundInboxAsync(maxResults: 100, ct)
            .ConfigureAwait(false);

        foreach (InboundUpdateInboxRecord inbox in pendingInbox)
        {
            if (await RelayPendingInboxRecordAsync(inbox, nowUtc, ct).ConfigureAwait(false))
            {
                processed++;
            }
        }

        IReadOnlyList<AccountRecord> activeAccounts = await _controlPlane
            .ListAccountsAsync(AccountStatus.Active, ct)
            .ConfigureAwait(false);

        foreach (AccountRecord account in activeAccounts)
        {
            processed += await RecoverAccountClaimableJobsAsync(account, ct).ConfigureAwait(false);
        }

        return processed;
    }

    private async Task<bool> RelayPendingInboxRecordAsync(
        InboundUpdateInboxRecord inbox,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        AccountRecord? account = await _controlPlane.GetAccountByIdAsync(inbox.UserId, ct).ConfigureAwait(false);
        if (account is null || account.Status != AccountStatus.Active)
        {
            await _controlPlane
                .UpdateInboundInboxStatusAsync(inbox.InboxId, InboundInboxRelayStatus.AbortedRevoked, nowUtc, ct)
                .ConfigureAwait(false);
            return false;
        }

        DurableTurnEnvelope? envelope = JsonSerializer.Deserialize<DurableTurnEnvelope>(inbox.EnvelopeJson);
        if (envelope is null)
        {
            await _controlPlane
                .UpdateInboundInboxStatusAsync(inbox.InboxId, InboundInboxRelayStatus.AbortedRevoked, nowUtc, ct)
                .ConfigureAwait(false);
            return false;
        }

        BackgroundJobKind kind = inbox.TopicPurpose == TopicPurpose.PersonalTrainer
            ? BackgroundJobKind.TrainerCoaching
            : BackgroundJobKind.ClinicalConsultation;

        _ = await _jobRepository.EnqueueOrGetJobAsync(
            inbox.UserId,
            new EnqueueBackgroundJobRequest(
                JobId: UuidV7.NewUuidV7(inbox.CreatedAtUtc),
                PatientId: inbox.PatientId,
                SourceUpdateId: inbox.InboxId,
                InitiatingTelegramUserId: envelope.SenderUserId,
                TelegramChatId: envelope.TelegramChatId,
                MessageThreadId: envelope.MessageThreadId,
                RouteId: inbox.RouteId,
                TopicPurpose: inbox.TopicPurpose,
                DedicatedBotUserId: null,
                AuthAllowlistRevision: inbox.AllowlistRevision,
                JobKind: kind,
                InputEnvelopeJson: inbox.EnvelopeJson,
                CreatedAtUtc: inbox.CreatedAtUtc),
            ct).ConfigureAwait(false);

        await _controlPlane
            .UpdateInboundInboxStatusAsync(inbox.InboxId, InboundInboxRelayStatus.Dispatched, nowUtc, ct)
            .ConfigureAwait(false);
        return true;
    }

    private async Task<int> RecoverAccountClaimableJobsAsync(AccountRecord account, CancellationToken ct)
    {
        string userVaultDb = _connectionFactory.KeyManager.GetUserMedicalDatabasePath(account.UserId);
        if (!File.Exists(userVaultDb))
        {
            return 0;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        IReadOnlyList<BackgroundJobRecord> claimable = await _jobRepository
            .ListClaimableJobsAsync(account.UserId, nowUtc, maxResults: 50, ct)
            .ConfigureAwait(false);

        int recovered = 0;
        foreach (BackgroundJobRecord candidate in claimable)
        {
            if (await TryRecoverSingleJobAsync(account, candidate, ct).ConfigureAwait(false))
            {
                recovered++;
            }
        }

        return recovered;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Recovery failure on one job must mark it failed without stalling sibling patient vaults.")]
    private async Task<bool> TryRecoverSingleJobAsync(
        AccountRecord account,
        BackgroundJobRecord candidate,
        CancellationToken ct)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        if (candidate.JobKind == BackgroundJobKind.StewardRebuild)
        {
            BackgroundJobRecord? claimedSteward = await _jobRepository
                .TryClaimJobAsync(account.UserId, candidate.JobId, DefaultWorkerLeaseOwner, _jobLeaseDuration, nowUtc, ct)
                .ConfigureAwait(false);
            if (claimedSteward is null)
            {
                return false;
            }

            return await _jobRepository
                .TryMarkCompletedAsync(account.UserId, claimedSteward.JobId, claimedSteward.LeaseGeneration, deliveredMessageId: null, _timeProvider.GetUtcNow(), ct)
                .ConfigureAwait(false);
        }

        if (!await IsJobAuthorizationStillValidAsync(account.UserId, candidate, ct).ConfigureAwait(false))
        {
            await _jobRepository
                .MarkTerminatedAsync(account.UserId, candidate.JobId, BackgroundJobStatus.CancelledAuthRevoked, "auth_revoked_on_recovery", nowUtc, ct)
                .ConfigureAwait(false);
            return false;
        }

        BackgroundJobRecord? claimed = await _jobRepository
            .TryClaimJobAsync(account.UserId, candidate.JobId, DefaultWorkerLeaseOwner, _jobLeaseDuration, nowUtc, ct)
            .ConfigureAwait(false);
        if (claimed is null)
        {
            return false;
        }

        try
        {
            if (claimed.JobStatus == BackgroundJobStatus.ReadyToDeliver && !string.IsNullOrWhiteSpace(claimed.VerifiedResponseOutboxJson))
            {
                return await DeliverStagedOutboxAndCompleteAsync(account.UserId, claimed, draft: null, ct).ConfigureAwait(false);
            }

            return await ReplayInterruptedReasoningJobAsync(account, claimed, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogRecoveredJobFailed(_logger, claimed.JobId, ex.GetType().Name);
            await _jobRepository
                .MarkTerminatedAsync(account.UserId, claimed.JobId, BackgroundJobStatus.Failed, ex.GetType().Name, _timeProvider.GetUtcNow(), ct)
                .ConfigureAwait(false);
            return false;
        }
    }

    private async Task<bool> ReplayInterruptedReasoningJobAsync(
        AccountRecord account,
        BackgroundJobRecord claimed,
        CancellationToken ct)
    {
        DurableTurnEnvelope? envelope = JsonSerializer.Deserialize<DurableTurnEnvelope>(claimed.InputEnvelopeJson);
        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, claimed.PatientId, ct).ConfigureAwait(false);
        if (envelope is null || patient is null)
        {
            await _jobRepository
                .MarkTerminatedAsync(account.UserId, claimed.JobId, BackgroundJobStatus.Failed, "invalid_envelope_or_patient", _timeProvider.GetUtcNow(), ct)
                .ConfigureAwait(false);
            return false;
        }

        if (claimed.JobKind == BackgroundJobKind.TrainerCoaching)
        {
            return await ReplayTrainerJobAsync(account, claimed, patient, envelope, ct).ConfigureAwait(false);
        }

        return await ReplayClinicalJobAsync(account, claimed, patient, envelope, ct).ConfigureAwait(false);
    }

    private async Task<bool> ReplayTrainerJobAsync(
        AccountRecord account,
        BackgroundJobRecord claimed,
        PatientProfile patient,
        DurableTurnEnvelope envelope,
        CancellationToken ct)
    {
        SqliteTrainerPatientScope trainerScope = CreateTrainerScope(
            account.UserId, patient, envelope.TelegramChatId, envelope.MessageThreadId, envelope.DetectedLocale);
        IReadOnlySet<string> names = await ResolveKnownPatientNamesAsync(account.UserId, patient, ct).ConfigureAwait(false);
        PersonalTrainerTurnResultDto result = await _trainerOrchestrator
            .ExecuteTurnAsync(trainerScope, envelope.PromptText, elicitationBridge: null, names, consultationBroker: null, progressSink: null, ct)
            .ConfigureAwait(false);
        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        string markdown = RichMessageFormatter.FormatTrainerTurnMarkdown(patient, age, result, [], envelope.DetectedLocale);
        return await StageAndDeliverOutboxAsync(account.UserId, claimed, new DurableOutboxPayload(markdown, []), draft: null, ct)
            .ConfigureAwait(false);
    }

    private async Task<bool> ReplayClinicalJobAsync(
        AccountRecord account,
        BackgroundJobRecord claimed,
        PatientProfile patient,
        DurableTurnEnvelope envelope,
        CancellationToken ct)
    {
        SqlitePatientClinicalScope clinicalScope = CreateClinicalScope(
            account.UserId, patient, envelope.TelegramChatId, envelope.MessageThreadId, envelope.DetectedLocale);
        IReadOnlySet<string> clinNames = await ResolveKnownPatientNamesAsync(account.UserId, patient, ct).ConfigureAwait(false);
        byte[]? recoveredImageBytes = await TryLoadEncryptedAttachmentBytesAsync(account.UserId, patient.PatientId, envelope, ct)
            .ConfigureAwait(false);
        try
        {
            IReadOnlyList<AiMedical.Harness.Abstractions.AgentImageAttachment>? recoveredAttachments =
                recoveredImageBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(envelope.AttachedBlobMimeType)
                    ? [new AiMedical.Harness.Abstractions.AgentImageAttachment("clinical-image", envelope.AttachedBlobMimeType, recoveredImageBytes)]
                    : null;

            (AiMedical.Domain.Ui.PatientIntakeSubmissionRecord? resumedIntake, ClinicalTriagePlanDto? resumedTriage) =
                await TryLoadCheckpointedIntakeResumeStateAsync(account.UserId, patient.PatientId, claimed, ct).ConfigureAwait(false);

            ClinicalTurnResultDto clinResult = await _clinicalOrchestrator
                .ExecuteTurnAsync(
                    clinicalScope,
                    envelope.PromptText,
                    elicitationBridge: null,
                    clinNames,
                    envelope.ActivePersona,
                    consultationBroker: null,
                    progressSink: null,
                    recoveredAttachments,
                    miniAppIntakeBridge: null,
                    resolvedIntakeSubmission: resumedIntake,
                    checkpointedTriagePlan: resumedTriage,
                    ct)
                .ConfigureAwait(false);
            PatientProfile latestPatient = await clinicalScope.GetPatientProfileAsync(ct).ConfigureAwait(false);
            ExactClinicalAge latestAge = latestPatient.GetCurrentAge(_timeProvider);
            string clinMarkdown = RichMessageFormatter.FormatClinicalTurnMarkdown(
                envelope.ActivePersona, latestPatient, latestAge, clinResult, [], envelope.DetectedLocale);
            string[] chartLoincs = clinResult.Advice.RequestedCharts?
                .Select(static c => c.LoincCode?.Value)
                .OfType<string>()
                .Where(static v => !string.IsNullOrWhiteSpace(v))
                .ToArray() ?? [];

            return await StageAndDeliverOutboxAsync(
                account.UserId,
                claimed,
                new DurableOutboxPayload(clinMarkdown, chartLoincs),
                draft: null,
                ct).ConfigureAwait(false);
        }
        finally
        {
            if (recoveredImageBytes is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(recoveredImageBytes);
            }
        }
    }

    private async Task<byte[]?> TryLoadEncryptedAttachmentBytesAsync(
        Guid userId,
        Guid patientId,
        DurableTurnEnvelope envelope,
        CancellationToken ct)
    {
        if (envelope.AttachedBlobId is not Guid blobId
            || string.IsNullOrWhiteSpace(envelope.AttachedBlobSha256Hex)
            || string.IsNullOrWhiteSpace(envelope.AttachedBlobMimeType))
        {
            return null;
        }

        Stream decrypted = await _blobStore
            .OpenDecryptedReadAsync(userId, patientId, blobId, envelope.AttachedBlobSha256Hex, ct)
            .ConfigureAwait(false);
        await using (decrypted.ConfigureAwait(false))
        {
            using MemoryStream ms = new();
            await decrypted.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
        }
    }

    private async Task<BackgroundJobRecord?> AcceptRelayAndClaimLiveTurnJobAsync(
        DurableTurnEnvelope envelope,
        BackgroundJobKind jobKind,
        CancellationToken ct)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        long allowlistRevision = await _controlPlane.GetAllowlistRevisionAsync(ct).ConfigureAwait(false);
        string envelopeJson = JsonSerializer.Serialize(envelope);

        long effectiveInboxId = envelope.SourceUpdateId != 0
            ? envelope.SourceUpdateId
            : -Math.Abs(BitConverter.ToInt64(UuidV7.NewUuidV7(nowUtc).ToByteArray(), 8) | 1L);

        _ = await _controlPlane.RecordInboundInboxAsync(
            new EnqueueInboundInboxRequest(
                UpdateId: effectiveInboxId,
                TelegramChatId: envelope.TelegramChatId,
                UserId: envelope.UserId,
                PatientId: envelope.PatientId,
                RouteId: envelope.RouteId,
                TopicPurpose: envelope.TopicPurpose,
                AllowlistRevision: allowlistRevision,
                EnvelopeJson: envelopeJson,
                ReceivedAtUtc: envelope.ReceivedAtUtc),
            ct).ConfigureAwait(false);

        BackgroundJobRecord enqueued = await _jobRepository.EnqueueOrGetJobAsync(
            envelope.UserId,
            new EnqueueBackgroundJobRequest(
                JobId: UuidV7.NewUuidV7(nowUtc),
                PatientId: envelope.PatientId,
                SourceUpdateId: effectiveInboxId,
                InitiatingTelegramUserId: envelope.SenderUserId,
                TelegramChatId: envelope.TelegramChatId,
                MessageThreadId: envelope.MessageThreadId,
                RouteId: envelope.RouteId,
                TopicPurpose: envelope.TopicPurpose,
                DedicatedBotUserId: null,
                AuthAllowlistRevision: allowlistRevision,
                JobKind: jobKind,
                InputEnvelopeJson: envelopeJson,
                CreatedAtUtc: nowUtc),
            ct).ConfigureAwait(false);

        await _controlPlane
            .UpdateInboundInboxStatusAsync(effectiveInboxId, InboundInboxRelayStatus.Dispatched, nowUtc, ct)
            .ConfigureAwait(false);

        if (!await IsJobAuthorizationStillValidAsync(envelope.UserId, enqueued, ct).ConfigureAwait(false))
        {
            await _jobRepository
                .MarkTerminatedAsync(envelope.UserId, enqueued.JobId, BackgroundJobStatus.CancelledAuthRevoked, "auth_revoked_at_claim", nowUtc, ct)
                .ConfigureAwait(false);
            return null;
        }

        return await _jobRepository
            .TryClaimJobAsync(envelope.UserId, enqueued.JobId, DefaultWorkerLeaseOwner, _jobLeaseDuration, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private async Task<bool> StageAndDeliverOutboxAsync(
        Guid userId,
        BackgroundJobRecord claimedJob,
        DurableOutboxPayload outboxPayload,
        DraftStreamSession? draft,
        CancellationToken ct)
    {
        string outboxJson = JsonSerializer.Serialize(outboxPayload);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        bool staged = await _jobRepository
            .TryStageReadyToDeliverAsync(userId, claimedJob.JobId, claimedJob.LeaseGeneration, outboxJson, nowUtc, ct)
            .ConfigureAwait(false);
        if (!staged)
        {
            return false;
        }

        BackgroundJobRecord stagedJob = claimedJob with
        {
            JobStatus = BackgroundJobStatus.ReadyToDeliver,
            VerifiedResponseOutboxJson = outboxJson,
        };
        return await DeliverStagedOutboxAndCompleteAsync(userId, stagedJob, draft, ct).ConfigureAwait(false);
    }

    private async Task<bool> DeliverStagedOutboxAndCompleteAsync(
        Guid userId,
        BackgroundJobRecord stagedJob,
        DraftStreamSession? draft,
        CancellationToken ct)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        if (!await IsJobAuthorizationStillValidAsync(userId, stagedJob, ct).ConfigureAwait(false))
        {
            await _jobRepository
                .MarkTerminatedAsync(userId, stagedJob.JobId, BackgroundJobStatus.CancelledAuthRevoked, "auth_revoked_pre_delivery", nowUtc, ct)
                .ConfigureAwait(false);
            return false;
        }

        DurableOutboxPayload? payload = stagedJob.VerifiedResponseOutboxJson is null
            ? null
            : JsonSerializer.Deserialize<DurableOutboxPayload>(stagedJob.VerifiedResponseOutboxJson);
        if (payload is null)
        {
            await _jobRepository
                .MarkTerminatedAsync(userId, stagedJob.JobId, BackgroundJobStatus.Failed, "missing_outbox_payload", nowUtc, ct)
                .ConfigureAwait(false);
            return false;
        }

        if (draft is not null)
        {
            await draft.StreamVerifiedPreviewAsync(payload.FormattedMarkdown, ct).ConfigureAwait(false);
        }

        BotWebAppKeyboardButton? outboxWebAppBtn = BuildOptionalOutboxWebAppButton(payload);
        int sentMessageId = outboxWebAppBtn is not null
            ? await ActiveTransport.SendRichMessageAsync(
                stagedJob.TelegramChatId,
                stagedJob.MessageThreadId,
                payload.FormattedMarkdown,
                webAppReplyButton: outboxWebAppBtn,
                removeReplyKeyboard: false,
                protectContent: payload.ProtectContent,
                ct: ct).ConfigureAwait(false)
            : await ActiveTransport.SendRichMessageAsync(
                stagedJob.TelegramChatId,
                stagedJob.MessageThreadId,
                payload.FormattedMarkdown,
                inlineKeyboard: null,
                protectContent: payload.ProtectContent,
                ct: ct).ConfigureAwait(false);

        if (payload.AttachedUiSessionId is Guid attachedUiSessionId)
        {
            await _uiSessionRepository
                .AttachTelegramMessageIdAsync(userId, attachedUiSessionId, sentMessageId, ct)
                .ConfigureAwait(false);
        }

        if (payload.RequestedChartLoincCodes.Count > 0)
        {
            await DeliverRequestedChartsFromOutboxAsync(userId, stagedJob, payload.RequestedChartLoincCodes, nowUtc, ct)
                .ConfigureAwait(false);
        }

        return await _jobRepository
            .TryMarkCompletedAsync(userId, stagedJob.JobId, stagedJob.LeaseGeneration, sentMessageId, _timeProvider.GetUtcNow(), ct)
            .ConfigureAwait(false);
    }

    private async Task DeliverRequestedChartsFromOutboxAsync(
        Guid userId,
        BackgroundJobRecord stagedJob,
        IReadOnlyList<string> chartLoincCodes,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(userId, stagedJob.PatientId, ct).ConfigureAwait(false);
        if (patient is null)
        {
            return;
        }

        DurableTurnEnvelope? env = JsonSerializer.Deserialize<DurableTurnEnvelope>(stagedJob.InputEnvelopeJson);
        string locale = env?.DetectedLocale ?? "en";
        SqlitePatientClinicalScope chartScope = CreateClinicalScope(
            userId, patient, stagedJob.TelegramChatId, stagedJob.MessageThreadId, locale);

        foreach (string loincValue in chartLoincCodes.Where(static code => !string.IsNullOrWhiteSpace(code)))
        {
            await RenderAndSendClinicalBiomarkerChartAsync(
                stagedJob.TelegramChatId, stagedJob.MessageThreadId, patient, chartScope, loincValue, locale, nowUtc, ct)
                .ConfigureAwait(false);
        }
    }

    private async Task<bool> IsJobAuthorizationStillValidAsync(
        Guid userId,
        BackgroundJobRecord job,
        CancellationToken ct)
    {
        AccountRecord? account = await _controlPlane.GetAccountByIdAsync(userId, ct).ConfigureAwait(false);
        if (account is null || account.Status != AccountStatus.Active)
        {
            return false;
        }

        if (job.InitiatingTelegramUserId > 0)
        {
            (TelegramBindingRecord Binding, AccountRecord BoundAccount)? activeBinding = await _controlPlane
                .GetActiveBindingAsync(job.InitiatingTelegramUserId, job.TelegramChatId, ct)
                .ConfigureAwait(false);
            if (activeBinding is null || activeBinding.Value.BoundAccount.UserId != userId)
            {
                return false;
            }
        }

        PatientProfile? targetPatient = await _medicalVault.GetPatientByIdAsync(userId, job.PatientId, ct).ConfigureAwait(false);
        if (targetPatient is null || targetPatient.IsArchived)
        {
            return false;
        }

        if (job.RouteId is Guid expectedRouteId)
        {
            TopicPatientRouteRecord? activeRoute = await _controlPlane
                .ResolveActiveTopicRouteAsync(job.TelegramChatId, job.MessageThreadId, ct)
                .ConfigureAwait(false);
            if (activeRoute is null || activeRoute.RouteId != expectedRouteId || activeRoute.PatientId != job.PatientId)
            {
                return false;
            }
        }

        return true;
    }

    [LoggerMessage(EventId = 2190, Level = LogLevel.Warning, Message = "Durable job {JobId} recovery failed with {ExceptionType}.")]
    private static partial void LogRecoveredJobFailed(ILogger logger, Guid jobId, string exceptionType);

    private async Task CancelActiveJobsForStoppedDraftAsync(
        long chatId,
        int messageThreadId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? route = await _controlPlane
            .ResolveActiveTopicRouteAsync(chatId, messageThreadId, ct)
            .ConfigureAwait(false);
        if (route is null)
        {
            return;
        }

        string userVaultDb = _connectionFactory.KeyManager.GetUserMedicalDatabasePath(route.UserId);
        if (!File.Exists(userVaultDb))
        {
            return;
        }

        _ = await _jobRepository
            .CancelActiveJobsInThreadAsync(route.UserId, chatId, messageThreadId, nowUtc, ct)
            .ConfigureAwait(false);
    }
}
