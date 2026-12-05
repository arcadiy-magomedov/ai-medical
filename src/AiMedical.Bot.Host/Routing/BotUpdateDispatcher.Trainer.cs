using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AiMedical.Bot.Host.Jobs;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.Training;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Harness.Training;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using static AiMedical.Bot.Host.Routing.BotSessionStateStore;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private async Task RefuseTrainerTopicUploadAsync(
        BotInboundUpdate update,
        AccountRecord account,
        TopicPatientRouteRecord trainerRoute,
        string detectedLocale,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? clinicalRoute = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(account.UserId, trainerRoute.PatientId, TopicPurpose.Clinical, ct)
            .ConfigureAwait(false);

        string displayName = account.DisplayName;
        string userVaultDb = _connectionFactory.KeyManager.GetUserMedicalDatabasePath(account.UserId);
        if (File.Exists(userVaultDb))
        {
            await MedicalVaultSchemaMigrator
                .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
                .ConfigureAwait(false);
            PatientProfile? profile = await _medicalVault
                .GetPatientByIdAsync(account.UserId, trainerRoute.PatientId, ct)
                .ConfigureAwait(false);
            if (profile is not null)
            {
                displayName = profile.DisplayName;
            }
        }

        string refusal = BotLocalizedTextCatalog.TrainerTopicUploadRefusedMessage(
            detectedLocale,
            displayName,
            clinicalRoute?.MessageThreadId);

        _ = await _transport.SendTextMessageAsync(
            update.ChatId,
            update.MessageThreadId,
            refusal,
            protectContent: true,
            ct: ct).ConfigureAwait(false);
    }

    private async Task HandleTrainerStartCommandAsync(
        BotInboundUpdate update,
        AccountRecord account,
        PatientProfile activePatient,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string topicTitle = BotLocalizedTextCatalog.FormatTrainerTopicTitle(activePatient.DisplayName);
        (int trainerThreadId, bool createdNewTopic) = await EnsurePersonalTrainerTopicRouteAsync(
            update.ChatId,
            account.UserId,
            activePatient,
            topicTitle,
            nowUtc,
            ct).ConfigureAwait(false);

        await SendAndPinTrainerWelcomeCardAsync(
            update.ChatId,
            account.UserId,
            activePatient,
            trainerThreadId,
            pinMessage: createdNewTopic,
            detectedLocale,
            ct).ConfigureAwait(false);

        if (update.MessageThreadId != trainerThreadId)
        {
            await SendTrainerTopicPointerReplyAsync(update.ChatId, update.MessageThreadId, topicTitle, trainerThreadId, detectedLocale, ct)
                .ConfigureAwait(false);
        }
    }

    private async Task SendAndPinTrainerWelcomeCardAsync(
        long chatId,
        Guid userId,
        PatientProfile activePatient,
        int trainerThreadId,
        bool pinMessage,
        string detectedLocale,
        CancellationToken ct)
    {
        SqliteTrainerPatientScope trainerScope = CreateTrainerScope(
            userId,
            activePatient,
            chatId,
            trainerThreadId,
            detectedLocale);

        TrainingGoalDto? activeGoal = await trainerScope.GetActiveTrainingGoalAsync(ct).ConfigureAwait(false);
        ExactClinicalAge age = activePatient.GetCurrentAge(_timeProvider);
        string statusCard = FormatTrainerWelcomeOrStatusCard(activePatient, age, activeGoal, detectedLocale);

        int sentId = await _transport.SendTextMessageAsync(
            chatId: chatId,
            messageThreadId: trainerThreadId,
            text: statusCard,
            inlineKeyboard: null,
            protectContent: true,
            ct: ct).ConfigureAwait(false);

        if (pinMessage)
        {
            await _transport.PinChatMessageIfPossibleAsync(chatId, sentId, ct).ConfigureAwait(false);
        }
    }

    private async Task<(int ThreadId, bool CreatedNew)> EnsurePersonalTrainerTopicRouteAsync(
        long chatId,
        Guid userId,
        PatientProfile activePatient,
        string topicTitle,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? existingRoute = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(userId, activePatient.PatientId, TopicPurpose.PersonalTrainer, ct)
            .ConfigureAwait(false);

        if (existingRoute is { RouteStatus: TopicRouteStatus.Active })
        {
            return (existingRoute.MessageThreadId, false);
        }

        int trainerThreadId = await ActiveTransport
            .CreateForumTopicAsync(chatId, topicTitle, SpecialistPersonaRegistry.GreenTopicColor, ct)
            .ConfigureAwait(false);
        if (trainerThreadId <= 0)
        {
            throw new InvalidOperationException("Personal Trainer Forum Topic must have MessageThreadId > 0.");
        }

        _ = await _controlPlane.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(
                RouteId: UuidV7.NewUuidV7(nowUtc),
                UserId: userId,
                TelegramChatId: chatId,
                MessageThreadId: trainerThreadId,
                PatientId: activePatient.PatientId,
                Relationship: activePatient.Relationship,
                TopicPurpose: TopicPurpose.PersonalTrainer,
                TimestampUtc: nowUtc),
            ct).ConfigureAwait(false);
        return (trainerThreadId, true);
    }

    private Task<int> SendTrainerTopicPointerReplyAsync(
        long chatId,
        int originThreadId,
        string topicTitle,
        int trainerThreadId,
        string locale,
        CancellationToken ct)
    {
        string threadNum = trainerThreadId.ToString(CultureInfo.InvariantCulture);
        string pointer = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => $"Тема Персонального тренера активна: \"{topicTitle}\" (#{threadNum}).",
            LanguageMirroringService.CzechLocale => $"Téma Osobního trenéra je aktivní: \"{topicTitle}\" (#{threadNum}).",
            _ => $"Personal Trainer thread ready: \"{topicTitle}\" (#{threadNum}).",
        };
        return _transport.SendTextMessageAsync(chatId, originThreadId, pointer, ct: ct);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal trainer topic turn handler binding verified patient, route, and timestamp.")]
    private async Task HandlePersonalTrainerTopicTurnAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        TopicPatientRouteRecord trainerRoute,
        string detectedLocale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ExactClinicalAge currentAge = activePatient.GetCurrentAge(_timeProvider);
        ClinicalMode modeSnapshot = activePatient.IsDemographicsConfirmed ? currentAge.Mode : ClinicalMode.Adult;
        _ = await _medicalVault.UpsertCopilotSessionForPurposeAsync(
            account.UserId,
            activePatient.PatientId,
            TopicPurpose.PersonalTrainer,
            $"trainer:{UuidV7.FormatCanonical(activePatient.PatientId)}",
            modeSnapshot,
            detectedLocale,
            nowUtc,
            ct).ConfigureAwait(false);

        SqliteTrainerPatientScope trainerScope = CreateTrainerScope(
            account.UserId,
            activePatient,
            update.ChatId,
            trainerRoute.MessageThreadId,
            detectedLocale);

        if (StartsWithCommand(trimmedText, "/trainer"))
        {
            string subArgs = ExtractCommandArguments(trimmedText, "/trainer");
            await DispatchTrainerSlashSubcommandAsync(update, senderUserId, account, activePatient, currentAge, trainerRoute, trainerScope, subArgs, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(trimmedText))
        {
            await ExecuteTrainerFreeTextTurnAsync(update, senderUserId, account, activePatient, currentAge, trainerRoute, trainerScope, trimmedText, forceOrchestratorTurn: false, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal trainer free-text workout log and coaching dispatcher.")]
    private async Task ExecuteTrainerFreeTextTurnAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        ExactClinicalAge currentAge,
        TopicPatientRouteRecord trainerRoute,
        SqliteTrainerPatientScope trainerScope,
        string trimmedText,
        bool forceOrchestratorTurn,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        DraftStreamSession draft = await _draftCoordinator
            .StartDraftSessionAsync(ActiveTransport, update.ChatId, trainerRoute.MessageThreadId, ct)
            .ConfigureAwait(false);
        await using (draft.ConfigureAwait(false))
        {
            TypingIndicatorLease typing = await StartTypingPulseAsync(update.ChatId, trainerRoute.MessageThreadId, draft.TurnToken).ConfigureAwait(false);
            await using (typing.ConfigureAwait(false))
            {
                try
                {
                    await ExecuteStreamedTrainerTurnCoreAsync(
                        update, senderUserId, account, activePatient, currentAge, trainerRoute, trainerScope, trimmedText, forceOrchestratorTurn, detectedLocale, nowUtc, draft)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (draft.WasStoppedByUser && !ct.IsCancellationRequested)
                {
                    _ = await _jobRepository
                        .CancelActiveJobsInThreadAsync(account.UserId, update.ChatId, trainerRoute.MessageThreadId, _timeProvider.GetUtcNow(), ct)
                        .ConfigureAwait(false);
                    _ = await ActiveTransport
                        .SendTextMessageAsync(update.ChatId, trainerRoute.MessageThreadId, FormatGenerationStoppedNotice(detectedLocale), protectContent: true, ct: ct)
                        .ConfigureAwait(false);
                }
            }
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Streams live progress drafts, runs local specialist consultations, and persists rich trainer coaching output.")]
    private async Task ExecuteStreamedTrainerTurnCoreAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        ExactClinicalAge currentAge,
        TopicPatientRouteRecord trainerRoute,
        SqliteTrainerPatientScope trainerScope,
        string trimmedText,
        bool forceOrchestratorTurn,
        string detectedLocale,
        DateTimeOffset nowUtc,
        DraftStreamSession draft)
    {
        CancellationToken turnCt = draft.TurnToken;
        IReadOnlySet<string> knownPatientNames = await ResolveKnownPatientNamesAsync(account.UserId, activePatient, turnCt)
            .ConfigureAwait(false);

        if (!forceOrchestratorTurn
            && !ExertionalRedFlagDetector.Detect(trimmedText).IsTriggered
            && ShouldUseDeterministicWorkoutLogFastPath(trimmedText)
            && await TryHandleFastWorkoutLogAsync(account, activePatient, update.ChatId, trainerRoute.MessageThreadId, trainerScope, trimmedText, knownPatientNames, detectedLocale, nowUtc, turnCt).ConfigureAwait(false))
        {
            return;
        }

        Guid? persistedTrainerRouteId = update.DedicatedBotPersona is null && trainerRoute.MessageThreadId > 0
            ? trainerRoute.RouteId
            : null;
        DurableTurnEnvelope envelope = new(
            SourceUpdateId: update.UpdateId,
            UserId: account.UserId,
            PatientId: activePatient.PatientId,
            SenderUserId: senderUserId,
            TelegramChatId: update.ChatId,
            MessageThreadId: trainerRoute.MessageThreadId,
            RouteId: persistedTrainerRouteId,
            TopicPurpose: TopicPurpose.PersonalTrainer,
            ActivePersona: SpecialistPersonaKind.PersonalTrainer,
            DetectedLocale: detectedLocale,
            PromptText: trimmedText,
            ForceTrainerOrchestrator: forceOrchestratorTurn,
            ReceivedAtUtc: nowUtc);

        BackgroundJobRecord? claimedJob = await AcceptRelayAndClaimLiveTurnJobAsync(envelope, BackgroundJobKind.TrainerCoaching, turnCt)
            .ConfigureAwait(false);
        if (claimedJob is null)
        {
            return;
        }

        string headerLine = BotLocalizedTextCatalog.FormatPatientContextHeader(detectedLocale, activePatient, currentAge, TopicPurpose.PersonalTrainer);
        IElicitationBridge elicitationBridge = _elicitationCoordinator.CreateScopedBridge(ActiveTransport, update.ChatId, trainerRoute.MessageThreadId, senderUserId, headerLine);
        LocalPersonaConsultationHub consultationHub = await CreateConsultationHubAsync(
            account.UserId, activePatient, update.ChatId, trainerRoute.MessageThreadId, detectedLocale, knownPatientNames, draft, turnCt)
            .ConfigureAwait(false);

        PersonalTrainerTurnResultDto turnResult = await _trainerOrchestrator
            .ExecuteTurnAsync(trainerScope, trimmedText, elicitationBridge, knownPatientNames, consultationHub, draft, turnCt)
            .ConfigureAwait(false);

        await DeliverDurableTrainerTurnResultAsync(
            account, activePatient, currentAge, claimedJob, turnResult, consultationHub.CompletedConsultations, draft, detectedLocale, nowUtc, turnCt)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal fast-path deterministic workout logger.")]
    private async Task<bool> TryHandleFastWorkoutLogAsync(
        AccountRecord account,
        PatientProfile activePatient,
        long chatId,
        int threadId,
        SqliteTrainerPatientScope trainerScope,
        string trimmedText,
        IReadOnlySet<string> knownPatientNames,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        WorkoutLogSummaryDto? logged = await _trainerOrchestrator
            .LogWorkoutFeedbackAsync(trainerScope, trimmedText, routineId: null, knownPatientNames, ct)
            .ConfigureAwait(false);
        if (logged is null)
        {
            return false;
        }

        await SendLoggedWorkoutConfirmationCardAsync(account, activePatient, chatId, threadId, logged, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
        return true;
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal /trainer subcommand router.")]
    private async Task DispatchTrainerSlashSubcommandAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        ExactClinicalAge currentAge,
        TopicPatientRouteRecord trainerRoute,
        SqliteTrainerPatientScope trainerScope,
        string subArgs,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (string.Equals(subArgs, "start", StringComparison.OrdinalIgnoreCase))
        {
            await HandleTrainerStartCommandAsync(update, account, activePatient, detectedLocale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (subArgs.StartsWith("progress", StringComparison.OrdinalIgnoreCase))
        {
            string exerciseArg = subArgs.Length == 8 ? string.Empty : subArgs[8..].Trim();
            await RenderAndSendTrainerProgressChartAsync(account, activePatient, update.ChatId, update.MessageThreadId, exerciseArg, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        string naturalPrompt = BuildNaturalTrainerSlashPrompt(subArgs, detectedLocale);
        await ExecuteTrainerFreeTextTurnAsync(
            update,
            senderUserId,
            account,
            activePatient,
            currentAge,
            trainerRoute,
            trainerScope,
            naturalPrompt,
            forceOrchestratorTurn: true,
            detectedLocale,
            nowUtc,
            ct).ConfigureAwait(false);
    }

    private static string BuildNaturalTrainerSlashPrompt(string subArgs, string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        if (string.IsNullOrWhiteSpace(subArgs))
        {
            return BuildDefaultProfileReviewPrompt(normalized);
        }

        if (subArgs.StartsWith("routine", StringComparison.OrdinalIgnoreCase))
        {
            string routineRest = subArgs.Length > 7 ? subArgs[7..].Trim() : string.Empty;
            return string.IsNullOrWhiteSpace(routineRest)
                ? BuildDefaultRoutinePrompt(normalized)
                : routineRest;
        }

        if (subArgs.StartsWith("goal", StringComparison.OrdinalIgnoreCase))
        {
            string goalRest = subArgs.Length > 4 ? subArgs[4..].Trim() : string.Empty;
            if (!string.IsNullOrWhiteSpace(goalRest))
            {
                return FormatGoalUpdateSlashPrompt(normalized, goalRest);
            }

            return BuildDefaultGoalPrompt(normalized);
        }

        return subArgs;
    }

    private static string FormatGoalUpdateSlashPrompt(string normalized, string goalRest) =>
        normalized switch
        {
            LanguageMirroringService.EnglishLocale => $"Set or update my training goal: {goalRest}",
            LanguageMirroringService.RussianLocale => $"Обнови мою цель тренировок: {goalRest}",
            LanguageMirroringService.CzechLocale => $"Nastav nebo uprav můj tréninkový cíl: {goalRest}",
            _ => $"\"Set or update training goal:\" {goalRest}",
        };

    private static string BuildDefaultProfileReviewPrompt(string normalized) =>
        normalized switch
        {
            LanguageMirroringService.EnglishLocale => "Review my current training profile, active goal, and training diary, and advise on the next steps.",
            LanguageMirroringService.RussianLocale => "Проанализируй мой текущий тренировочный профиль, цели и дневник, и предложи следующие шаги.",
            LanguageMirroringService.CzechLocale => "Zhodnoť můj aktuální tréninkový profil, cíle a deník a navrhni další postup.",
            LanguageMirroringService.UkrainianLocale => "Проаналізуй мій тренувальний профіль, цілі та щоденник і порадь наступні кроки.",
            LanguageMirroringService.GermanLocale => "Prüfe mein aktuelles Trainingsprofil, mein Ziel und mein Trainingstagebuch und empfiehl die nächsten Schritte.",
            LanguageMirroringService.SpanishLocale => "Revisa mi perfil de entrenamiento actual, mi objetivo y mi diario, y aconseja los siguientes pasos.",
            LanguageMirroringService.FrenchLocale => "Analyse mon profil d'entraînement, mon objectif actif et mon journal, puis conseille les prochaines étapes.",
            LanguageMirroringService.PolishLocale => "Przeanalizuj mój profil treningowy, cel oraz dziennik treningowy i zaproponuj kolejne kroki.",
            LanguageMirroringService.ItalianLocale => "Valuta il mio profilo di allenamento, l'obiettivo attivo e il diario e consiglia i prossimi passi.",
            LanguageMirroringService.PortugueseLocale => "Avalie meu perfil de treino atual, meu objetivo e diário e oriente os próximos passos.",
            _ => $"\"Review training profile and diary and advise next steps in '{normalized}'.\"",
        };

    private static string BuildDefaultGoalPrompt(string normalized) =>
        normalized switch
        {
            LanguageMirroringService.EnglishLocale => "Help me define and save my training goal, weekly schedule, session duration, and available equipment.",
            LanguageMirroringService.RussianLocale => "Помоги сформулировать и сохранить цель тренировок, график в неделю и доступный инвентарь.",
            LanguageMirroringService.CzechLocale => "Pomoz mi nastavit a uložit tréninkový cíl, týdenní rozvrh a dostupné vybavení.",
            LanguageMirroringService.UkrainianLocale => "Допоможи сформулювати і зберегти мету тренувань, тижневий графік та доступний інвентар.",
            LanguageMirroringService.GermanLocale => "Hilf mir, mein Trainingsziel, meinen Wochenplan und meine verfügbare Ausrüstung festzulegen.",
            LanguageMirroringService.SpanishLocale => "Ayúdame a definir y guardar mi objetivo de entrenamiento, frecuencia semanal y equipo disponible.",
            LanguageMirroringService.FrenchLocale => "Aide-moi à définir et enregistrer mon objectif d'entraînement, ma fréquence hebdomadaire et mon équipement.",
            LanguageMirroringService.PolishLocale => "Pomóż mi określić i zapisać cel treningowy, plan tygodniowy oraz dostępny sprzęt.",
            LanguageMirroringService.ItalianLocale => "Aiutami a definire e salvare il mio obiettivo di allenamento, la frequenza settimanale e l'attrezzatura.",
            LanguageMirroringService.PortugueseLocale => "Ajude-me a definir e guardar meu objetivo de treino, frequência semanal e equipamento disponível.",
            _ => $"\"Help define and save training goal and schedule in '{normalized}'.\"",
        };

    private async Task HandleTrainerCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        string data,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        TopicPatientRouteRecord? route = await _controlPlane
            .ResolveActiveTopicRouteAsync(update.ChatId, update.MessageThreadId, ct)
            .ConfigureAwait(false);
        if (route is null || route.UserId != account.UserId || route.TopicPurpose != TopicPurpose.PersonalTrainer)
        {
            return;
        }

        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, route.PatientId, ct).ConfigureAwait(false);
        if (patient is null)
        {
            return;
        }

        if (data.StartsWith("wset:", StringComparison.Ordinal))
        {
            await HandleWorkoutSetInlineCallbackAsync(update, account, data, locale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (data.StartsWith("tprg:", StringComparison.Ordinal))
        {
            string exerciseSlug = data["tprg:".Length..];
            await RenderAndSendTrainerProgressChartAsync(account, patient, update.ChatId, route.MessageThreadId, exerciseSlug, locale, nowUtc, ct)
                .ConfigureAwait(false);
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal workout log confirmation card sender registering [Edit Set] and [Flag Pain] buttons.")]
    private async Task SendLoggedWorkoutConfirmationCardAsync(
        AccountRecord account,
        PatientProfile patient,
        long chatId,
        int threadId,
        WorkoutLogSummaryDto logged,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string cardMarkdown = RichMessageFormatter.FormatWorkoutConfirmationMarkdown(patient, age, logged, normalized);

        WorkoutSetRecordDto? primarySet = logged.LoggedSession.Sets.Count > 0 ? logged.LoggedSession.Sets[0] : null;
        if (primarySet is null)
        {
            _ = await ActiveTransport.SendRichMessageAsync(chatId, threadId, cardMarkdown, inlineKeyboard: null, protectContent: true, ct: ct).ConfigureAwait(false);
            return;
        }

        WorkoutSetCallbackTarget target = new(
            account.UserId, patient.PatientId, chatId, threadId, ConfirmationMessageId: null,
            primarySet.WorkoutSetId, primarySet.ExerciseDisplayName, primarySet.Reps, primarySet.LoadKg,
            ComputeDefaultExpiry(nowUtc));
        string token = _stateStore.RegisterWorkoutSetTarget(target);
        IReadOnlyList<IReadOnlyList<BotInlineButton>> buttons = BuildWorkoutActionButtons(normalized, token);

        int messageId = await ActiveTransport.SendRichMessageAsync(chatId, threadId, cardMarkdown, buttons, protectContent: true, ct: ct)
            .ConfigureAwait(false);
        _stateStore.AttachConfirmationMessageId(token, messageId);
    }

    private static IReadOnlyList<IReadOnlyList<BotInlineButton>> BuildWorkoutActionButtons(string normalizedLocale, string token8)
    {
        (string editLabel, string painLabel) = WorkoutActionLabels(normalizedLocale);
        return
        [
            [
                new BotInlineButton(editLabel, $"wset:{token8}:edit"),
                new BotInlineButton(painLabel, $"wset:{token8}:pain"),
            ],
        ];
    }

    private async Task HandleWorkoutSetInlineCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string data,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string[] parts = data.Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return;
        }

        string token8 = parts[1];
        string op = parts[2];
        WorkoutSetCallbackTarget? target = _stateStore.TryGetWorkoutSetTarget(token8, nowUtc);
        if (target is null || target.UserId != account.UserId || target.ChatId != update.ChatId || target.MessageThreadId != update.MessageThreadId)
        {
            return;
        }

        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        if (string.Equals(op, "edit", StringComparison.Ordinal))
        {
            _stateStore.SetPendingWorkoutMutation(
                update.ChatId,
                update.MessageThreadId,
                new PendingWorkoutMutationPrompt(WorkoutMutationKind.EditSet, token8));

            string editPrompt = normalized switch
            {
                LanguageMirroringService.RussianLocale => $"Изменение подхода ({target.ExerciseDisplayName}): отправьте новые повторения и вес, например `10 82.5` или `10x82.5kg RPE 8`:",
                LanguageMirroringService.CzechLocale => $"Úprava série ({target.ExerciseDisplayName}): zadejte nová opakování a váhu, např. `10 82.5` nebo `10x82.5kg RPE 8`:",
                _ => $"Edit Set ({target.ExerciseDisplayName}): reply with updated reps and load (e.g., `10 82.5` or `10x82.5kg RPE 8`):",
            };
            _ = await _transport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, editPrompt, forceReply: true, ct: ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(op, "pain", StringComparison.Ordinal))
        {
            _stateStore.SetPendingWorkoutMutation(
                update.ChatId,
                update.MessageThreadId,
                new PendingWorkoutMutationPrompt(WorkoutMutationKind.FlagPain, token8));

            string painPrompt = normalized switch
            {
                LanguageMirroringService.RussianLocale => $"Сообщение о боли ({target.ExerciseDisplayName}): укажите локализацию, выраженность (1-10) и описание (например: `поясница | 5 | тянущая боль в нижней точке`):",
                LanguageMirroringService.CzechLocale => $"Nahlášení bolesti ({target.ExerciseDisplayName}): uveďte místo, intenzitu (1-10) a poznámku (např. `bedra | 5 | tah ve spodní pozici`):",
                _ => $"Report Pain ({target.ExerciseDisplayName}): reply with location, severity (1-10), and notes (e.g., `lower back | 5 | tight pull at bottom`):",
            };
            _ = await _transport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, painPrompt, forceReply: true, ct: ct).ConfigureAwait(false);
        }
    }

    private async Task ApplyPendingWorkoutMutationFromTextAsync(
        BotInboundUpdate update,
        AccountRecord account,
        PendingWorkoutMutationPrompt prompt,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        WorkoutSetCallbackTarget? target = _stateStore.TryGetWorkoutSetTarget(prompt.TargetToken8, nowUtc);
        _ = _stateStore.ClearPendingWorkoutMutation(update.ChatId, update.MessageThreadId);
        if (target is null || target.UserId != account.UserId)
        {
            return;
        }

        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, target.PatientId, ct).ConfigureAwait(false);
        if (patient is null)
        {
            return;
        }

        SqliteTrainerPatientScope trainerScope = CreateTrainerScope(account.UserId, patient, update.ChatId, target.MessageThreadId, locale);
        IReadOnlySet<string> knownPatientNames = await ResolveKnownPatientNamesAsync(account.UserId, patient, ct)
            .ConfigureAwait(false);
        UpdateWorkoutSetRequestDto updateRequest = prompt.Kind == WorkoutMutationKind.EditSet
            ? BuildEditSetUpdateRequest(target, trimmedText)
            : BuildFlagPainUpdateRequest(target, trimmedText);

        WorkoutSetUpdatedDto? updated = await _trainerOrchestrator
            .UpdateWorkoutSetInlineAsync(trainerScope, updateRequest, knownPatientNames, ct)
            .ConfigureAwait(false);
        updated ??= await trainerScope.UpdateWorkoutSetAsync(updateRequest, ct).ConfigureAwait(false);

        bool confirmedPediatric = patient.IsDemographicsConfirmed && patient.GetCurrentAge(_timeProvider).IsPediatric;
        string updatedCardText = FormatUpdatedSetCardText(target.ExerciseDisplayName, confirmedPediatric, updated, trimmedText, locale);
        if (target.ConfirmationMessageId is int cardMsgId)
        {
            await _transport.EditMessageTextAsync(update.ChatId, cardMsgId, updatedCardText, inlineKeyboard: null, ct: ct).ConfigureAwait(false);
            return;
        }

        _ = await _transport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, updatedCardText, ct: ct).ConfigureAwait(false);
    }

    private static string FormatUpdatedSetCardText(
        string exerciseDisplayName,
        bool confirmedPediatric,
        WorkoutSetUpdatedDto updated,
        string rawInput,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        StringBuilder sb = new();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{exerciseDisplayName} — Set Updated");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- {updated.UpdatedSet.Reps} reps @ {(updated.UpdatedSet.LoadKg ?? 0m):0.0} kg | Session Tonnage: {updated.UpdatedSessionTonnageKg:0.0} kg");

        if (updated.UpdatedSet.EstimatedOneRepMaxKg is decimal updatedE1Rm && !confirmedPediatric)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Recomputed e1RM: {updatedE1Rm:0.0} kg");
        }

        if (updated.UpdatedSet.PainFlag)
        {
            string sevText = updated.UpdatedSet.PainSeverity?.ToString(CultureInfo.InvariantCulture) ?? "?";
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Pain Flagged: {updated.UpdatedSet.PainLocation ?? "unspecified"} (severity {sevText}/10)");
        }

        ExertionalRedFlagDetectionResult redFlag = ExertionalRedFlagDetector.Detect(rawInput);
        if (redFlag.IsTriggered)
        {
            sb.AppendLine();
            sb.AppendLine(SafetyDisclaimers.GetExertionalStopBanner(normalized, redFlag.TriggerCodes));
        }

        return sb.ToString().TrimEnd();
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal trainer turn result presenter supporting durable outbox staging, streaming preview, and rich markdown.")]
    private async Task DeliverDurableTrainerTurnResultAsync(
        AccountRecord account,
        PatientProfile patient,
        ExactClinicalAge currentAge,
        BackgroundJobRecord claimedJob,
        PersonalTrainerTurnResultDto result,
        IReadOnlyList<SpecialistConsultationRecord>? consultations,
        DraftStreamSession? draft,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (result.LoggedWorkout is WorkoutLogSummaryDto loggedWorkout && result.VerifiedRoutineProposal is null)
        {
            await SendLoggedWorkoutConfirmationCardAsync(account, patient, claimedJob.TelegramChatId, claimedJob.MessageThreadId, loggedWorkout, locale, nowUtc, ct)
                .ConfigureAwait(false);
            _ = await _jobRepository
                .TryMarkCompletedAsync(account.UserId, claimedJob.JobId, claimedJob.LeaseGeneration, deliveredMessageId: null, _timeProvider.GetUtcNow(), ct)
                .ConfigureAwait(false);
            return;
        }

        string formattedMarkdown = RichMessageFormatter.FormatTrainerTurnMarkdown(patient, currentAge, result, consultations, locale);
        DurableOutboxPayload trainerOutbox = await BuildTrainerOutboxWithOptionalMiniAppAsync(
            account.UserId, patient.PatientId, claimedJob, result, currentAge.IsPediatric, formattedMarkdown, locale, ct)
            .ConfigureAwait(false);
        _ = await StageAndDeliverOutboxAsync(
            account.UserId,
            claimedJob,
            trainerOutbox,
            draft,
            ct).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal trainer progression PNG chart builder and sender.")]
    private async Task RenderAndSendTrainerProgressChartAsync(
        AccountRecord account,
        PatientProfile patient,
        long chatId,
        int threadId,
        string rawExerciseFilter,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        TypingIndicatorLease typing = await StartTypingPulseAsync(chatId, threadId, ct).ConfigureAwait(false);
        await using (typing.ConfigureAwait(false))
        {
            (TrainingDiaryAnalysisDto diaryAnalysis, List<PersistedWorkoutSessionSnapshot> capturedSessions) =
                await LoadTrainerChartAnalysisAndSnapshotsAsync(account.UserId, patient, chatId, threadId, locale, ct).ConfigureAwait(false);

            ExactClinicalAge age = patient.GetAgeAt(DateOnly.FromDateTime(nowUtc.UtcDateTime));
            bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
            string normalizedLocale = LanguageMirroringService.NormalizeLocale(locale);
            (string resolvedCode, MovementPattern? pattern, List<TrainingProgressionPointDto> points) = BuildTrainerProgressionPoints(
                capturedSessions, diaryAnalysis, rawExerciseFilter, confirmedPediatric);

            if (points.Count == 0)
            {
                await SendEmptyTrainerProgressNoticeAsync(chatId, threadId, normalizedLocale, ct).ConfigureAwait(false);
                return;
            }

            TrainingProgressionChartSpecDto spec = CreateTrainerChartSpec(patient, age, resolvedCode, pattern, points, normalizedLocale);
            ReadOnlyMemory<byte> pngBytes = await _trainerChartRenderer.RenderProgressionChartPngAsync(spec, ct).ConfigureAwait(false);
            List<IReadOnlyList<BotInlineButton>> quickPickRows = BuildTrainerExerciseQuickPicks(diaryAnalysis);

            string disclaimer = SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalizedLocale, confirmedPediatric);
            string caption = string.Create(
                CultureInfo.InvariantCulture,
                $"{patient.DisplayName} — {resolvedCode} ({points.Count} session(s) | 7d Tonnage: {diaryAnalysis.Acute7DayTonnageKg:0.0} kg)\n{disclaimer}");
            if (caption.Length > 1000)
            {
                caption = caption[..1000];
            }

            _ = await _transport.SendPhotoPngAsync(
                pngBytes,
                chatId: chatId,
                messageThreadId: threadId,
                fileName: $"trainer-progress-{resolvedCode}.png",
                caption: caption,
                inlineKeyboard: quickPickRows.Count > 0 ? quickPickRows : null,
                protectContent: true,
                ct: ct).ConfigureAwait(false);
        }
    }

    private async Task<(TrainingDiaryAnalysisDto Analysis, List<PersistedWorkoutSessionSnapshot> Snapshots)> LoadTrainerChartAnalysisAndSnapshotsAsync(
        Guid userId,
        PatientProfile patient,
        long chatId,
        int threadId,
        string locale,
        CancellationToken ct)
    {
        List<PersistedWorkoutSessionSnapshot> capturedSessions = [];
        TrainerExecutionScope execScope = new(
            userId,
            patient.PatientId,
            patient.Relationship,
            chatId,
            threadId,
            patient.DateOfBirth,
            patient.SexAtBirth,
            locale,
            isDemographicsConfirmed: patient.IsDemographicsConfirmed);

        SqliteTrainerPatientScope chartScope = new(
            execScope,
            _connectionFactory,
            _timeProvider,
            diaryAnalyticsDelegate: (scope, goal, sessions, asOf, lookback) =>
            {
                capturedSessions = [.. sessions];
                return BuildFallbackDiarySummaryFromSnapshots(scope, goal, sessions, asOf, lookback);
            });

        TrainingDiaryAnalysisDto analysis = await chartScope.GetTrainingDiaryAnalysisAsync(180, ct).ConfigureAwait(false);
        return (analysis, capturedSessions);
    }

    private Task<int> SendEmptyTrainerProgressNoticeAsync(long chatId, int threadId, string normalizedLocale, CancellationToken ct)
    {
        string noData = normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => "В дневнике тренировок пока нет записанных сессий для построения графика прогресса.",
            LanguageMirroringService.CzechLocale => "V tréninkovém deníku zatím nejsou žádné záznamy pro vykreslení grafu.",
            _ => "No logged workout sessions were found yet to render a progression chart.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, noData, ct: ct);
    }

    private static TrainingProgressionChartSpecDto CreateTrainerChartSpec(
        PatientProfile patient,
        ExactClinicalAge age,
        string resolvedCode,
        MovementPattern? pattern,
        List<TrainingProgressionPointDto> points,
        string normalizedLocale)
    {
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        bool suppressOneRm = confirmedPediatric || points.All(static p => !p.EstimatedOneRepMaxKg.HasValue);
        string subtitle = patient.IsDemographicsConfirmed
            ? $"{patient.DisplayName} ({age.Years.ToString(CultureInfo.InvariantCulture)}y, {age.Mode})"
            : patient.DisplayName;
        string xAxis = string.Equals(normalizedLocale, LanguageMirroringService.RussianLocale, StringComparison.Ordinal) ? "Дата" : "Date";
        return new TrainingProgressionChartSpecDto(
            ExerciseCode: resolvedCode,
            MovementPattern: pattern,
            TitleLocalized: $"Training Progression — {resolvedCode}",
            SubtitleLocalized: subtitle,
            XAxisLabelLocalized: xAxis,
            TonnageYAxisLabelLocalized: "Tonnage (kg)",
            StrengthYAxisLabelLocalized: suppressOneRm ? null : "e1RM (kg)",
            LocaleTag: normalizedLocale,
            SuppressOneRepMaxCurve: suppressOneRm,
            Points: points);
    }

    private static List<IReadOnlyList<BotInlineButton>> BuildTrainerExerciseQuickPicks(TrainingDiaryAnalysisDto diaryAnalysis)
    {
        List<IReadOnlyList<BotInlineButton>> quickPickRows = [];
        foreach (ExerciseProgressionSummaryDto exProg in diaryAnalysis.ExerciseProgressions.Take(4))
        {
            string callback = $"tprg:{exProg.ExerciseCode}";
            if (Encoding.UTF8.GetByteCount(callback) <= BotInlineButton.MaxCallbackDataBytes)
            {
                quickPickRows.Add([new BotInlineButton(exProg.ExerciseDisplayName, callback)]);
            }
        }

        return quickPickRows;
    }

    private static (string ExerciseCode, MovementPattern? Pattern, List<TrainingProgressionPointDto> Points) BuildTrainerProgressionPoints(
        List<PersistedWorkoutSessionSnapshot> sessions,
        TrainingDiaryAnalysisDto analysis,
        string rawExerciseFilter,
        bool isPediatric)
    {
        List<PersistedWorkoutSessionSnapshot> ordered = sessions.OrderBy(static s => s.PerformedAtUtc).ToList();
        if (ordered.Count == 0)
        {
            return ("summary", null, []);
        }

        string? matchedCode = ResolveRequestedExerciseCode(ordered, rawExerciseFilter);
        List<TrainingProgressionPointDto> points = [];
        MovementPattern? resolvedPattern = null;

        foreach (PersistedWorkoutSessionSnapshot session in ordered)
        {
            List<WorkoutSetRecordDto> relevantSets = matchedCode is null
                ? [.. session.Sets]
                : session.Sets.Where(s => string.Equals(s.ExerciseCode, matchedCode, StringComparison.OrdinalIgnoreCase)).ToList();

            if (relevantSets.Count == 0)
            {
                continue;
            }

            resolvedPattern ??= matchedCode is null ? null : relevantSets[0].MovementPattern;
            decimal tonnage = relevantSets.Sum(static s => s.TonnageKg);
            decimal? maxE1Rm = isPediatric
                ? null
                : relevantSets.Where(static s => s.EstimatedOneRepMaxKg.HasValue).Select(static s => s.EstimatedOneRepMaxKg).Max();
            WorkoutSetRecordDto? topSet = relevantSets.OrderByDescending(static s => s.LoadKg ?? 0m).FirstOrDefault();
            List<decimal> rpes = relevantSets.Where(static s => s.Rpe.HasValue).Select(static s => s.Rpe!.Value).ToList();
            decimal? meanRpe = rpes.Count > 0 ? Math.Round(rpes.Average(), 2, MidpointRounding.AwayFromZero) : null;

            points.Add(new TrainingProgressionPointDto(
                PerformedAtUtc: session.PerformedAtUtc,
                TonnageKg: tonnage,
                EstimatedOneRepMaxKg: maxE1Rm,
                TopSetLoadKg: topSet?.LoadKg,
                TopSetReps: topSet?.Reps,
                BodyweightKg: session.BodyweightKg,
                MeanWorkingRpe: meanRpe,
                HasPainFlag: relevantSets.Any(static s => s.PainFlag),
                IsDeloadSession: analysis.DeloadRecommended && session == ordered[^1]));
        }

        return (matchedCode ?? "summary", resolvedPattern, points);
    }

    private static string? ResolveRequestedExerciseCode(
        List<PersistedWorkoutSessionSnapshot> sessions,
        string rawFilter)
    {
        if (string.IsNullOrWhiteSpace(rawFilter))
        {
            return null;
        }

        string trimmed = rawFilter.Trim();
        string normalizedCandidate = NormalizeAsciiSlug(trimmed);
        List<WorkoutSetRecordDto> allSets = sessions.SelectMany(static s => s.Sets).ToList();

        WorkoutSetRecordDto? direct = allSets.FirstOrDefault(
            s => string.Equals(s.ExerciseCode, normalizedCandidate, StringComparison.OrdinalIgnoreCase)
                 || s.ExerciseDisplayName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                 || s.ExerciseCode.Contains(normalizedCandidate, StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
        {
            return direct.ExerciseCode;
        }

        CalculationOutcome<IReadOnlyList<LoggedWorkoutSetInputDto>> probe = WorkoutFeedbackParser.Parse($"{trimmed} 1x10 20kg");
        if (probe.IsSuccess && probe.Value is { Count: > 0 } parsed)
        {
            string canonicalSlug = parsed[0].ExerciseCode;
            if (allSets.Any(s => string.Equals(s.ExerciseCode, canonicalSlug, StringComparison.OrdinalIgnoreCase)))
            {
                return canonicalSlug;
            }
        }

        return normalizedCandidate;
    }

    private static TrainingDiaryAnalysisDto BuildFallbackDiarySummaryFromSnapshots(
        TrainerExecutionScope scope,
        TrainingGoalDto? activeGoal,
        IReadOnlyList<PersistedWorkoutSessionSnapshot> sessions,
        DateTimeOffset asOfUtc,
        int lookbackDays)
    {
        _ = activeGoal;
        DateTimeOffset cutoff7d = asOfUtc.AddDays(-7);
        decimal acute7d = sessions.Where(s => s.PerformedAtUtc >= cutoff7d).SelectMany(static s => s.Sets).Sum(static s => s.TonnageKg);
        decimal total28d = sessions.Where(s => s.PerformedAtUtc >= asOfUtc.AddDays(-28)).SelectMany(static s => s.Sets).Sum(static s => s.TonnageKg);
        decimal chronicAvg = Math.Round(total28d / 4m, 2, MidpointRounding.AwayFromZero);
        ExactClinicalAge age = scope.ResolveAgeAt(DateOnly.FromDateTime(asOfUtc.UtcDateTime));
        bool confirmedPediatric = scope.IsDemographicsConfirmed && age.IsPediatric;

        List<ExerciseProgressionSummaryDto> exSummaries = sessions
            .SelectMany(static s => s.Sets)
            .GroupBy(static s => s.ExerciseCode, StringComparer.Ordinal)
            .Select(g =>
            {
                WorkoutSetRecordDto last = g.Last();
                return new ExerciseProgressionSummaryDto(
                    ExerciseCode: g.Key,
                    ExerciseDisplayName: last.ExerciseDisplayName,
                    MovementPattern: last.MovementPattern,
                    IsUnilateral: last.IsUnilateral,
                    ProgressionState: ExerciseProgressionState.Maintaining,
                    ExposureCount: g.Count(),
                    LatestExposureTonnageKg: last.TonnageKg,
                    LatestTopSetLoadKg: last.LoadKg,
                    LatestTopSetReps: last.Reps,
                    LatestEstimatedOneRepMaxKg: confirmedPediatric ? null : last.EstimatedOneRepMaxKg,
                    PreviousEstimatedOneRepMaxKg: null,
                    EstimatedOneRepMaxDeltaKg: null,
                    MeanWorkingRpe: last.Rpe,
                    HasActivePainFlag: g.Any(static x => x.PainFlag),
                    GuardCodes: confirmedPediatric ? ["PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN"] : []);
            })
            .ToList();

        return new TrainingDiaryAnalysisDto(
            BasedOnDiaryThroughUtc: sessions.Count > 0 ? sessions.Max(static s => s.PerformedAtUtc) : asOfUtc,
            LookbackDays: lookbackDays,
            AnalyzedSessionCount: sessions.Count,
            Acute7DayTonnageKg: acute7d,
            Chronic28DayWeeklyAverageTonnageKg: chronicAvg,
            AcuteChronicWorkloadRatio: null,
            WeekOverWeekTonnageDeltaPercent: null,
            WorkloadRiskZone: AcwrRiskZone.InsufficientChronicHistory,
            WeeklyVolumeSpikeDetected: false,
            DeloadRecommended: false,
            AdherencePercentage: null,
            ExerciseProgressions: exSummaries,
            PainRegressionAlerts: [],
            CalculationProvenanceIds: [UuidV7.FormatCanonical(UuidV7.NewUuidV7(asOfUtc))]);
    }

    private async Task<IReadOnlySet<string>> ResolveKnownPatientNamesAsync(
        Guid userId,
        PatientProfile activePatient,
        CancellationToken ct)
    {
        IReadOnlyList<PatientProfile> householdPatients = await _medicalVault
            .ListHouseholdPatientsAsync(userId, includeArchived: true, ct)
            .ConfigureAwait(false);
        return LlmPromptPiiScrubber.ExtractKnownPatientNames(activePatient, householdPatients);
    }

    private SqliteTrainerPatientScope CreateTrainerScope(
        Guid userId,
        PatientProfile patient,
        long chatId,
        int messageThreadId,
        string detectedLocale)
    {
        TrainerExecutionScope execScope = new(
            userId: userId,
            patientId: patient.PatientId,
            relationship: patient.Relationship,
            telegramChatId: chatId,
            messageThreadId: messageThreadId,
            dateOfBirth: patient.DateOfBirth,
            sexAtBirth: patient.SexAtBirth,
            detectedTurnLanguage: detectedLocale,
            isDemographicsConfirmed: patient.IsDemographicsConfirmed);

        return new SqliteTrainerPatientScope(execScope, _connectionFactory, _timeProvider);
    }

    private static string FormatTrainerWelcomeOrStatusCard(
        PatientProfile patient,
        ExactClinicalAge age,
        TrainingGoalDto? activeGoal,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(normalized, patient, age, TopicPurpose.PersonalTrainer);
        string disclaimer = SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, confirmedPediatric);

        string goalSection = activeGoal is null
            ? (normalized switch
            {
                LanguageMirroringService.RussianLocale =>
                    "Опишите в свободной форме ваши цели, желаемое число тренировок в неделю и доступный инвентарь для составления программы, либо записывайте выполненные подходы напрямую (например: \"3x10 румынская тяга 80 кг\").",
                LanguageMirroringService.CzechLocale =>
                    "Popište volně své tréninkové cíle, týdenní rozvrh a dostupné vybavení pro sestavení plánu, nebo rovnou zapisujte odcvičené série (např. \"3x10 rumunský mrtvý tah 80 kg\").",
                _ =>
                    "Share your training goals, weekly schedule, and available equipment in conversation to build a tailored routine, or log completed sets directly (for example: \"3 sets of 10 reps Romanian deadlift 80 kg\").",
            })
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Active Goal: {BotLocalizedTextCatalog.GoalDisplayLabel(normalized, activeGoal.GoalType)} ({activeGoal.DaysPerWeek}d/wk x {activeGoal.SessionMinutes}m — {activeGoal.TargetSummary})");

        return $"{header}\n\n{goalSection}\n\n{disclaimer}";
    }

    private static (string EditLabel, string PainLabel) WorkoutActionLabels(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => ("Изменить подход", "Сообщить о боли"),
            LanguageMirroringService.CzechLocale => ("Upravit sérii", "Nahlásit bolest"),
            _ => ("Edit Set", "Report Pain"),
        };

    private static string BuildDefaultRoutinePrompt(string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        return normalized switch
        {
            LanguageMirroringService.EnglishLocale => "Generate the next safe, diary-grounded workout routine for my active training goal.",
            LanguageMirroringService.RussianLocale => "Составь следующую безопасную программу тренировок на основе дневника и медицинского профиля.",
            LanguageMirroringService.CzechLocale => "Sestav další bezpečný tréninkový plán podle deníku a zdravotního profilu.",
            LanguageMirroringService.UkrainianLocale => "Склади наступний безпечний план тренувань на основі щоденника та медичного профілю.",
            LanguageMirroringService.GermanLocale => "Erstelle meinen nächsten sicheren Trainingsplan auf Basis von Tagebuch und Medizinprofil.",
            LanguageMirroringService.SpanishLocale => "Genera mi siguiente rutina segura de entrenamiento basada en mi diario y perfil médico.",
            LanguageMirroringService.FrenchLocale => "Génère mon prochain programme d'entraînement sécurisé basé sur mon journal et profil médical.",
            LanguageMirroringService.PolishLocale => "Ułóż kolejny bezpieczny plan treningowy na podstawie dziennika i profilu medycznego.",
            LanguageMirroringService.ItalianLocale => "Genera la prossima scheda di allenamento sicura basata sul diario e sul profilo medico.",
            LanguageMirroringService.PortugueseLocale => "Gere meu próximo plano de treino seguro com base no diário e no perfil médico.",
            _ => $"\"Generate next safe diary-grounded workout routine in '{normalized}'.\"",
        };
    }

    private static bool ShouldUseDeterministicWorkoutLogFastPath(string trimmedText)
    {
        if (trimmedText.Contains('?', StringComparison.Ordinal)
            || ConversationalTrainerCoachingIntentRegex().IsMatch(trimmedText))
        {
            return false;
        }

        CalculationOutcome<IReadOnlyList<LoggedWorkoutSetInputDto>> parsed = WorkoutFeedbackParser.Parse(trimmedText);
        return parsed.IsSuccess
            && parsed.Value is { Count: > 0 } sets
            && sets.All(static set => set.Reps > 0);
    }

    [GeneratedRegex(
        @"(?<![\p{L}])(?:goals?|routines?|programs?|schedules?|days?\s+(?:per|a)\s+week|times?\s+(?:per|a)\s+week|per\s+session|hypertrophy|recomposition|please\s+(?:build|write|create|help)|цел[ьиюя]\p{L}*|программ\p{L}*|план\p{L}*|расписан\p{L}*|в\s+неделю|гипертроф\p{L}*|c[ií]l\p{L}*|rozpis\p{L}*|tr[eé]ninkov\p{L}*\s+pl[aá]n|t[yý]dn[eě])(?![\p{L}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 500)]
    private static partial Regex ConversationalTrainerCoachingIntentRegex();

    private static string NormalizeAsciiSlug(string input)
    {
        Span<char> chars = stackalloc char[Math.Min(input.Length, 80)];
        int len = 0;
        foreach (char c in input)
        {
            if (len >= chars.Length)
            {
                break;
            }

            if (c is ' ' or '-')
            {
                chars[len++] = '_';
            }
            else
            {
                chars[len++] = char.ToLower(c, CultureInfo.InvariantCulture);
            }
        }

        return new string(chars[..len]);
    }

    private static UpdateWorkoutSetRequestDto BuildEditSetUpdateRequest(WorkoutSetCallbackTarget target, string rawInput)
    {
        string normalized = rawInput.Replace(',', '.');
        string[] tokens = normalized.Split([' ', 'x', '×', '@'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        int? reps = null;
        decimal? loadKg = null;
        decimal? rpe = null;

        int index = 0;
        while (index < tokens.Length)
        {
            string tok = tokens[index].TrimEnd('k', 'g', 'K', 'G', 'r', 'e', 'p', 's');
            if (string.Equals(tokens[index], "RPE", StringComparison.OrdinalIgnoreCase)
                && index + 1 < tokens.Length
                && decimal.TryParse(tokens[index + 1], NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsedRpe)
                && parsedRpe is >= 1.0m and <= 10.0m)
            {
                rpe = parsedRpe;
                index += 2;
                continue;
            }

            if (!reps.HasValue && int.TryParse(tok, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedReps) && parsedReps is >= 1 and <= 200)
            {
                reps = parsedReps;
                index++;
                continue;
            }

            if (!loadKg.HasValue && decimal.TryParse(tok, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsedLoad) && parsedLoad is >= 0m and <= 1000m)
            {
                loadKg = parsedLoad;
            }

            index++;
        }

        return new UpdateWorkoutSetRequestDto(
            WorkoutSetId: target.WorkoutSetId,
            Reps: reps ?? target.CurrentReps,
            LoadKg: loadKg ?? target.CurrentLoadKg,
            DurationSeconds: null,
            DistanceMeters: null,
            Rir: null,
            Rpe: rpe,
            PainFlag: null,
            PainLocation: null,
            PainSeverity: null,
            PainNotes: null);
    }

    private static UpdateWorkoutSetRequestDto BuildFlagPainUpdateRequest(WorkoutSetCallbackTarget target, string rawInput)
    {
        string[] segments = rawInput.Split(['|', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string location = "unspecified";
        int severity = 5;
        string? notes = rawInput.Trim();

        if (segments.Length >= 1)
        {
            location = segments[0];
        }

        foreach (string seg in segments)
        {
            if (int.TryParse(seg.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsedSev) && parsedSev is >= 1 and <= 10)
            {
                severity = parsedSev;
                break;
            }
        }

        if (segments.Length >= 3)
        {
            notes = string.Join("; ", segments[2..]);
        }

        return new UpdateWorkoutSetRequestDto(
            WorkoutSetId: target.WorkoutSetId,
            Reps: null,
            LoadKg: null,
            DurationSeconds: null,
            DistanceMeters: null,
            Rir: null,
            Rpe: null,
            PainFlag: true,
            PainLocation: location.Length > 120 ? location[..120] : location,
            PainSeverity: severity,
            PainNotes: notes is { Length: > 300 } ? notes[..300] : notes);
    }
}
