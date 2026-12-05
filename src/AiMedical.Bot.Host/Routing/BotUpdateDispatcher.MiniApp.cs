using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using AiMedical.Bot.Host.Jobs;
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
        _miniAppOptions.Enabled && _miniAppRelayService is not null;

    private static IReadOnlyList<IReadOnlyList<BotInlineButton>>? BuildOptionalOutboxWebAppKeyboard(DurableOutboxPayload payload)
    {
        if (string.IsNullOrWhiteSpace(payload.WebAppButtonText) || string.IsNullOrWhiteSpace(payload.WebAppLaunchUrl))
        {
            return null;
        }

        return [[BotInlineButton.FromWebApp(payload.WebAppButtonText, payload.WebAppLaunchUrl)]];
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
                sourceChannel: null, validatedPayload: null, eventSeq: null, eventPayloadSha256Hex: null, nowUtc, ct)
                .ConfigureAwait(false);
            if (cancelled.Outcome == IntakeCasOutcome.Won)
            {
                _ = await ActiveTransport.SendTextMessageAsync(
                    update.ChatId, route.MessageThreadId, FormatGenerationStoppedNotice(locale), protectContent: true, ct: ct)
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
            eventSeq: null,
            eventPayloadSha256Hex: null,
            nowUtc,
            ct).ConfigureAwait(false);

        if (cas.Outcome != IntakeCasOutcome.Won)
        {
            return false;
        }

        _ = await RecoverAccountClaimableJobsAsync(account, ct).ConfigureAwait(false);
        return true;
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Parks clinical job in awaiting_user_input and delivers Two-Phase E2EE Mini App card (SPEC-13 F5).")]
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
        if (!IsMiniAppProvisioningAvailable)
        {
            return false;
        }

        long botId = claimedJob.DedicatedBotUserId ?? 0L;
        string buttonLabel = LocalizeOpenIntakeButton(locale);
        (UiSessionRecord createdSession, BotInlineButton webAppButton) = await _miniAppRelayService!
            .ProvisionSessionAndCreateButtonAsync(
                userId,
                patient.PatientId,
                claimedJob.TelegramChatId,
                claimedJob.MessageThreadId,
                botId,
                claimedJob.TopicPurpose,
                pendingIntake.SurfaceSpec,
                buttonLabel,
                parentJobId: claimedJob.JobId,
                ct: ct)
            .ConfigureAwait(false);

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

        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        string cardMarkdown = RichMessageFormatter.FormatClinicalTurnMarkdown(persona, patient, age, turnResult, [], locale);
        await draft.StreamVerifiedPreviewAsync(cardMarkdown, ct).ConfigureAwait(false);

        int msgId = await ActiveTransport.SendRichMessageAsync(
            claimedJob.TelegramChatId,
            claimedJob.MessageThreadId,
            cardMarkdown,
            inlineKeyboard: [[webAppButton]],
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

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Projects approved Personal Trainer routine into DurableOutboxPayload with Two-Phase E2EE Mini App button.")]
    private async Task<DurableOutboxPayload> BuildTrainerOutboxWithOptionalMiniAppAsync(
        Guid userId,
        Guid patientId,
        BackgroundJobRecord claimedJob,
        PersonalTrainerTurnResultDto result,
        bool isPediatric,
        string formattedMarkdown,
        string locale,
        CancellationToken ct)
    {
        if (!IsMiniAppProvisioningAvailable)
        {
            return new DurableOutboxPayload(formattedMarkdown, []);
        }

        UiSurfaceSpecDto? workoutSurface = WorkoutUiSurfaceProjector.TryProjectApprovedTurn(result, isPediatric);
        if (workoutSurface is null)
        {
            return new DurableOutboxPayload(formattedMarkdown, []);
        }

        Guid? boundRoutineId = result.SavedRoutine?.RoutineId;
        string btnLabel = LocalizeOpenWorkoutButton(locale);
        (UiSessionRecord created, BotInlineButton btn) = await _miniAppRelayService!
            .ProvisionSessionAndCreateButtonAsync(
                userId,
                patientId,
                claimedJob.TelegramChatId,
                claimedJob.MessageThreadId,
                claimedJob.DedicatedBotUserId ?? 0L,
                TopicPurpose.PersonalTrainer,
                workoutSurface,
                btnLabel,
                boundRoutineId: boundRoutineId,
                ct: ct)
            .ConfigureAwait(false);

        return new DurableOutboxPayload(
            FormattedMarkdown: formattedMarkdown,
            RequestedChartLoincCodes: [],
            ProtectContent: true,
            WebAppButtonText: btn.Text,
            WebAppLaunchUrl: btn.WebAppUrl,
            AttachedUiSessionId: created.UiSessionId);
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

    private async Task<BotInlineButton?> TryProvisionHitlTableMiniAppButtonAsync(
        AccountRecord account,
        PatientProfile patient,
        long chatId,
        int threadId,
        StagedExtractionDraftRecord draft,
        string locale,
        CancellationToken ct)
    {
        if (!IsMiniAppProvisioningAvailable)
        {
            return null;
        }

        UiSurfaceSpecDto? tableSurface = HitlTableUiSurfaceProjector.TryProjectStagedDraft(
            draft, patient, expectedRevision: 1, hasHardDobQuarantine: false, locale);
        if (tableSurface is null)
        {
            return null;
        }

        string label = LocalizeOpenTableEditorButton(locale);
        (_, BotInlineButton btn) = await _miniAppRelayService!
            .ProvisionSessionAndCreateButtonAsync(
                account.UserId,
                patient.PatientId,
                chatId,
                threadId,
                authenticatingBotUserId: 0L,
                TopicPurpose.Clinical,
                tableSurface,
                label,
                boundExtractionId: draft.ExtractionId,
                ct: ct)
            .ConfigureAwait(false);
        return btn;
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
