using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using AiMedical.Bot.Host.Jobs;
using AiMedical.Bot.Host.MiniApp;
using AiMedical.Bot.Host.MiniApp.Projectors;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Training;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private bool IsMiniAppProvisioningAvailable =>
        _miniAppOptions.Enabled && !string.IsNullOrWhiteSpace(_miniAppOptions.PublicBaseUrl);

    private static BotWebAppKeyboardButton? BuildOptionalOutboxWebAppButton(DurableOutboxPayload payload)
    {
        if (string.IsNullOrWhiteSpace(payload.WebAppButtonText) || string.IsNullOrWhiteSpace(payload.WebAppLaunchUrl))
        {
            return null;
        }

        return new BotWebAppKeyboardButton(payload.WebAppButtonText, payload.WebAppLaunchUrl);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Routes inbound Message.WebAppData into MiniAppSessionReducer and resumes pending jobs.")]
    private async Task HandleInboundWebAppDataAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        TopicPurpose activePurpose,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        (bool accepted, bool resumedIntakeJob) = await _miniAppReducer.ProcessWebAppDataAsync(
            ActiveTransport,
            account,
            activePatient,
            senderUserId,
            update.ChatId,
            update.MessageThreadId,
            activePurpose,
            detectedLocale,
            update.WebAppDataJson,
            nowUtc,
            ct).ConfigureAwait(false);

        if (accepted && resumedIntakeJob)
        {
            _ = await RecoverAccountClaimableJobsAsync(account, ct).ConfigureAwait(false);
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Mints CSPRNG session_nonce, encodes #p= launch URL (<= 4096 chars), and persists ui_sessions row.")]
    private async Task<(UiSessionRecord Session, BotWebAppKeyboardButton Button)?> TryProvisionStaticMiniAppButtonAsync(
        Guid userId,
        PatientProfile patient,
        ExactClinicalAge age,
        long telegramChatId,
        int messageThreadId,
        TopicPurpose topicPurpose,
        SpecialistPersonaKind? explicitPersona,
        UiSurfaceSpecDto surfaceSpec,
        string buttonLabelLocalized,
        string locale,
        DateTimeOffset nowUtc,
        Guid? parentJobId = null,
        Guid? boundExtractionId = null,
        Guid? boundRoutineId = null,
        CancellationToken ct = default)
    {
        if (!IsMiniAppProvisioningAvailable)
        {
            return null;
        }

        Guid uiSessionId = UuidV7.NewUuidV7(nowUtc);
        string sessionNonce = MiniAppFragmentCodec.MintSessionNonce();
        UiSessionStatus initialStatus = surfaceSpec.Mode == UiSurfaceMode.Collect
            ? UiSessionStatus.AwaitingSubmission
            : UiSessionStatus.Active;

        PatientHeaderBadgeDto header = PatientHeaderBadgeFactory.Create(patient, age, topicPurpose, locale, explicitPersona);
        var envelope = new UiSurfaceEnvelopeDto(uiSessionId, header, surfaceSpec, "{}", initialStatus);
        var fragment = new MiniAppFragmentPayloadDto(1, uiSessionId, sessionNonce, envelope);

        if (!MiniAppFragmentCodec.TryBuildLaunchUrl(_miniAppOptions.PublicBaseUrl, fragment, out string? launchUrl)
            || string.IsNullOrWhiteSpace(launchUrl))
        {
            return null;
        }

        TimeSpan ttl = TimeSpan.FromMinutes(Math.Clamp(_miniAppOptions.SessionTtlMinutes, 5, 10080));
        UiSessionRecord created = await _uiSessionRepository.CreateSessionAsync(
            userId,
            new CreateUiSessionRequest(
                UiSessionId: uiSessionId,
                PatientId: patient.PatientId,
                ParentJobId: parentJobId,
                BoundExtractionId: boundExtractionId,
                BoundRoutineId: boundRoutineId,
                TelegramChatId: telegramChatId,
                MessageThreadId: messageThreadId,
                TopicPurpose: topicPurpose,
                Mode: surfaceSpec.Mode,
                PrimaryKind: surfaceSpec.PrimaryKind,
                SessionNonce: sessionNonce,
                SurfaceSpecJson: JsonSerializer.Serialize(surfaceSpec),
                CurrentStateJson: "{}",
                InitialStatus: initialStatus,
                CreatedAtUtc: nowUtc,
                ExpiresAtUtc: nowUtc + ttl),
            ct).ConfigureAwait(false);

        return (created, new BotWebAppKeyboardButton(buttonLabelLocalized, launchUrl));
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Disambiguates cancellation vs chat fallback while a Mini App intake session is awaiting_submission (SPEC-13 F6).")]
    private async Task<bool> TryHandlePendingClinicalIntakeChatReplyAsync(
        BotInboundUpdate update,
        AccountRecord account,
        PatientProfile patient,
        TopicPatientRouteRecord route,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSessionRecord? pending = await _uiSessionRepository
            .GetLatestPendingIntakeInThreadAsync(account.UserId, update.ChatId, route.MessageThreadId, nowUtc, ct)
            .ConfigureAwait(false);
        if (pending is null)
        {
            return false;
        }

        if (IsCancellationPhrase(trimmedText))
        {
            IntakeResolutionResult cancelled = await _uiSessionRepository.TryResolveIntakeSessionAtomicallyAsync(
                account.UserId, patient.PatientId, pending.UiSessionId, UiSessionStatus.Cancelled,
                sourceChannel: null, validatedPayload: null, nowUtc, ct)
                .ConfigureAwait(false);
            if (cancelled.Outcome == IntakeCasOutcome.Won)
            {
                _ = await ActiveTransport.SendTextMessageAsync(
                    update.ChatId, route.MessageThreadId, FormatGenerationStoppedNotice(locale),
                    webAppReplyButton: null, removeReplyKeyboard: true, protectContent: true, ct: ct)
                    .ConfigureAwait(false);
            }

            return true;
        }

        var chatAnswer = new ValidatedIntakeAnswerItemDto(
            FieldId: "chat_fallback_reply",
            TemplateId: IntakeQuestionCatalog.SymptomOnset,
            Kind: IntakeFieldKind.LongText,
            TextValue: trimmedText.Length <= 800 ? trimmedText : trimmedText[..800]);
        var chatPayload = new ValidatedIntakePayloadDto([chatAnswer], []);

        IntakeResolutionResult cas = await _uiSessionRepository.TryResolveIntakeSessionAtomicallyAsync(
            account.UserId,
            patient.PatientId,
            pending.UiSessionId,
            UiSessionStatus.SupersededByChat,
            IntakeSubmissionSourceChannel.ChatFallback,
            chatPayload,
            nowUtc,
            ct).ConfigureAwait(false);

        if (cas.Outcome != IntakeCasOutcome.Won)
        {
            return false;
        }

        _ = await RecoverAccountClaimableJobsAsync(account, ct).ConfigureAwait(false);
        return true;
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Parks clinical job in awaiting_user_input and delivers static #p= Mini App reply button (SPEC-13 F5).")]
    private async Task<bool> TryParkAndDeliverClinicalIntakeMiniAppAsync(
        Guid userId,
        PatientProfile patient,
        BackgroundJobRecord claimedJob,
        ClinicalTurnResultDto turnResult,
        IntakeFormRequestDto pendingIntake,
        SpecialistPersonaKind persona,
        string locale,
        DateTimeOffset nowUtc,
        DraftStreamSession draft,
        CancellationToken ct)
    {
        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        string buttonLabel = LocalizeOpenIntakeButton(locale);
        (UiSessionRecord Session, BotWebAppKeyboardButton Button)? provisioned = await TryProvisionStaticMiniAppButtonAsync(
            userId,
            patient,
            age,
            claimedJob.TelegramChatId,
            claimedJob.MessageThreadId,
            claimedJob.TopicPurpose,
            persona,
            pendingIntake.SurfaceSpec,
            buttonLabel,
            locale,
            nowUtc,
            parentJobId: claimedJob.JobId,
            ct: ct).ConfigureAwait(false);

        if (provisioned is null)
        {
            return false;
        }

        (UiSessionRecord createdSession, BotWebAppKeyboardButton webAppButton) = provisioned.Value;
        string checkpointJson = JsonSerializer.Serialize(new CheckpointedIntakeJobState(
            Stage: "post_intake_resume",
            UiSessionId: UuidV7.FormatCanonical(createdSession.UiSessionId),
            SubmissionId: null,
            TriagePlan: turnResult.CheckpointedTriagePlan));
        string pendingElicitJson = JsonSerializer.Serialize(new { uiSessionId = UuidV7.FormatCanonical(createdSession.UiSessionId) });

        bool parked = await _jobRepository.TryParkAwaitingUserInputAsync(
            userId, claimedJob.JobId, claimedJob.LeaseGeneration, "awaiting_intake_submission",
            checkpointJson, pendingElicitJson, createdSession.ExpiresAtUtc, nowUtc, ct)
            .ConfigureAwait(false);
        if (!parked)
        {
            return false;
        }

        string cardMarkdown = RichMessageFormatter.FormatClinicalTurnMarkdown(persona, patient, age, turnResult, [], locale);
        await draft.StreamVerifiedPreviewAsync(cardMarkdown, ct).ConfigureAwait(false);

        int msgId = await ActiveTransport.SendRichMessageAsync(
            claimedJob.TelegramChatId,
            claimedJob.MessageThreadId,
            cardMarkdown,
            webAppReplyButton: webAppButton,
            removeReplyKeyboard: false,
            protectContent: true,
            ct: ct).ConfigureAwait(false);
        await _uiSessionRepository.AttachTelegramMessageIdAsync(userId, createdSession.UiSessionId, msgId, ct).ConfigureAwait(false);
        return true;
    }

    private async Task<(PatientIntakeSubmissionRecord? Submission, ClinicalTriagePlanDto? TriagePlan)> TryLoadCheckpointedIntakeResumeStateAsync(
        Guid userId,
        Guid patientId,
        BackgroundJobRecord claimed,
        CancellationToken ct)
    {
        if (!string.Equals(claimed.CurrentStage, "post_intake_resume", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(claimed.CheckpointJson))
        {
            return (null, null);
        }

        CheckpointedIntakeJobState? state = JsonSerializer.Deserialize<CheckpointedIntakeJobState>(claimed.CheckpointJson);
        if (state is null)
        {
            return (null, null);
        }

        PatientIntakeSubmissionRecord? sub = null;
        if (Guid.TryParseExact(state.SubmissionId, "D", out Guid subId))
        {
            sub = await _uiSessionRepository.GetIntakeSubmissionByIdAsync(userId, patientId, subId, ct).ConfigureAwait(false);
        }

        return (sub, state.TriagePlan);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Projects approved Personal Trainer routine into DurableOutboxPayload with static #p= Mini App button.")]
    private async Task<DurableOutboxPayload> BuildTrainerOutboxWithOptionalMiniAppAsync(
        Guid userId,
        PatientProfile patient,
        BackgroundJobRecord claimedJob,
        PersonalTrainerTurnResultDto result,
        ExactClinicalAge currentAge,
        string formattedMarkdown,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSurfaceSpecDto? workoutSurface = WorkoutUiSurfaceProjector.TryProjectApprovedTurn(result, currentAge.IsPediatric);
        if (workoutSurface is null)
        {
            return new DurableOutboxPayload(formattedMarkdown, []);
        }

        Guid? boundRoutineId = result.SavedRoutine?.RoutineId;
        string btnLabel = LocalizeOpenWorkoutButton(locale);
        (UiSessionRecord Session, BotWebAppKeyboardButton Button)? provisioned = await TryProvisionStaticMiniAppButtonAsync(
            userId,
            patient,
            currentAge,
            claimedJob.TelegramChatId,
            claimedJob.MessageThreadId,
            TopicPurpose.PersonalTrainer,
            SpecialistPersonaKind.PersonalTrainer,
            workoutSurface,
            btnLabel,
            locale,
            nowUtc,
            boundRoutineId: boundRoutineId,
            ct: ct).ConfigureAwait(false);

        if (provisioned is null)
        {
            return new DurableOutboxPayload(formattedMarkdown, []);
        }

        return new DurableOutboxPayload(
            FormattedMarkdown: formattedMarkdown,
            RequestedChartLoincCodes: [],
            ProtectContent: true,
            WebAppButtonText: provisioned.Value.Button.Text,
            WebAppLaunchUrl: provisioned.Value.Button.WebAppUrl,
            AttachedUiSessionId: provisioned.Value.Session.UiSessionId);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal clinical turn envelope factory.")]
    private static DurableTurnEnvelope BuildClinicalDurableTurnEnvelope(
        long sourceUpdateId,
        Guid userId,
        Guid patientId,
        long senderUserId,
        long chatId,
        int threadId,
        Guid? routeId,
        SpecialistPersonaKind activePersona,
        string detectedLocale,
        string trimmedText,
        DateTimeOffset nowUtc,
        EncryptedBlobDescriptor? attachedBlob,
        string? attachedBlobMimeType) =>
        new(
            SourceUpdateId: sourceUpdateId,
            UserId: userId,
            PatientId: patientId,
            SenderUserId: senderUserId,
            TelegramChatId: chatId,
            MessageThreadId: threadId,
            RouteId: routeId,
            TopicPurpose: SpecialistPersonaRegistry.GetByPersona(activePersona).Purpose,
            ActivePersona: activePersona,
            DetectedLocale: detectedLocale,
            PromptText: trimmedText,
            ForceTrainerOrchestrator: false,
            ReceivedAtUtc: nowUtc,
            AttachedBlobId: attachedBlob?.BlobId,
            AttachedBlobSha256Hex: attachedBlob?.PlaintextSha256Hex,
            AttachedBlobMimeType: attachedBlobMimeType);

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Attaches optional static #p= table editor KeyboardButton.WithWebApp below staged HITL extraction card.")]
    private async Task MaybeSendHitlTableMiniAppReplyKeyboardAsync(
        AccountRecord account,
        PatientProfile patient,
        long chatId,
        int threadId,
        StagedExtractionDraftRecord draft,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!IsMiniAppProvisioningAvailable)
        {
            return;
        }

        UiSurfaceSpecDto? tableSurface = HitlTableUiSurfaceProjector.TryProjectStagedDraft(
            draft, patient, expectedRevision: 1, hasHardDobQuarantine: false, locale);
        if (tableSurface is null)
        {
            return;
        }

        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        string label = LocalizeOpenTableEditorButton(locale);
        (UiSessionRecord Session, BotWebAppKeyboardButton Button)? provisioned = await TryProvisionStaticMiniAppButtonAsync(
            account.UserId,
            patient,
            age,
            chatId,
            threadId,
            TopicPurpose.Clinical,
            SpecialistPersonaKind.GeneralPhysician,
            tableSurface,
            label,
            locale,
            nowUtc,
            boundExtractionId: draft.ExtractionId,
            ct: ct).ConfigureAwait(false);

        if (provisioned is null)
        {
            return;
        }

        int msgId = await _transport.SendTextMessageAsync(
            chatId,
            threadId,
            label,
            webAppReplyButton: provisioned.Value.Button,
            removeReplyKeyboard: false,
            protectContent: true,
            ct: ct).ConfigureAwait(false);
        await _uiSessionRepository.AttachTelegramMessageIdAsync(account.UserId, provisioned.Value.Session.UiSessionId, msgId, ct)
            .ConfigureAwait(false);
    }

    private static bool IsCancellationPhrase(string text)
    {
        string trimmed = text.Trim();
        return string.Equals(trimmed, "stop", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "/cancel", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "cancel", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "отмени", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "отмена", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "стоп", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "zrušit", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "zrusit", StringComparison.OrdinalIgnoreCase);
    }

    private static string LocalizeOpenIntakeButton(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Заполнить анкету симптомов",
            LanguageMirroringService.CzechLocale => "Vyplnit dotazník příznaků",
            _ => "Open Symptom Form",
        };

    private static string LocalizeOpenWorkoutButton(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Открыть трекер тренировки",
            LanguageMirroringService.CzechLocale => "Otevřít tréninkový deník",
            _ => "Open Workout Companion",
        };

    private static string LocalizeOpenTableEditorButton(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Проверить и изменить таблицу",
            LanguageMirroringService.CzechLocale => "Upravit tabulku hodnot",
            _ => "Review & Edit Table",
        };

    private sealed record CheckpointedIntakeJobState(
        [property: System.Text.Json.Serialization.JsonPropertyName("stage")] string Stage,
        [property: System.Text.Json.Serialization.JsonPropertyName("uiSessionId")] string? UiSessionId,
        [property: System.Text.Json.Serialization.JsonPropertyName("submissionId")] string? SubmissionId,
        [property: System.Text.Json.Serialization.JsonPropertyName("triagePlan")] ClinicalTriagePlanDto? TriagePlan);
}
