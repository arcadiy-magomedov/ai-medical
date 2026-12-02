using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.Training;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Harness.Training;
using AiMedical.Storage.Repositories;
using static AiMedical.Bot.Host.Routing.BotSessionStateStore;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private static readonly string[] _canonicalEquipmentOptions =
    [
        "barbell_rack",
        "dumbbells",
        "machines_cables",
        "kettlebells_bands",
        "bodyweight_pullup",
        "cardio_erg",
    ];

    private async Task RefuseTrainerTopicUploadAsync(
        BotInboundUpdate update,
        AccountRecord account,
        TopicPatientRouteRecord trainerRoute,
        string detectedLocale,
        CancellationToken ct)
    {
        if (update.MessageId is int refusedUploadMessageId)
        {
            await _transport.DeleteMessageIfPossibleAsync(update.ChatId, refusedUploadMessageId, ct).ConfigureAwait(false);
        }

        TopicPatientRouteRecord? clinicalRoute = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(account.UserId, trainerRoute.PatientId, TopicPurpose.Clinical, ct)
            .ConfigureAwait(false);

        string displayName = account.DisplayName;
        string userVaultDb = _connectionFactory.KeyManager.GetUserMedicalDatabasePath(account.UserId);
        if (File.Exists(userVaultDb))
        {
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
            inlineKeyboard: [[new BotInlineButton(SetGoalButtonLabel(detectedLocale), "tgoal:start")]],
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

        int trainerThreadId = await _transport.CreateForumTopicAsync(chatId, topicTitle, ct).ConfigureAwait(false);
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

    private static string SetGoalButtonLabel(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "🎯 Задать цель тренировок (/trainer goal)",
            LanguageMirroringService.CzechLocale => "🎯 Nastavit tréninkový cíl (/trainer goal)",
            _ => "🎯 Set Training Goal (/trainer goal)",
        };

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
            LanguageMirroringService.RussianLocale => $"🏋️ Тема Персонального тренера активна: «{topicTitle}» (#{threadNum}).",
            LanguageMirroringService.CzechLocale => $"🏋️ Téma Osobního trenéra je aktivní: „{topicTitle}“ (#{threadNum}).",
            _ => $"🏋️ Personal Trainer Topic ready: \"{topicTitle}\" (#{threadNum}).",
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
        _ = await _medicalVault.UpsertCopilotSessionForPurposeAsync(
            account.UserId,
            activePatient.PatientId,
            TopicPurpose.PersonalTrainer,
            $"trainer:{UuidV7.FormatCanonical(activePatient.PatientId)}",
            currentAge.Mode,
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
            await DispatchTrainerSlashSubcommandAsync(update, senderUserId, account, activePatient, trainerScope, subArgs, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(trimmedText))
        {
            await ExecuteTrainerFreeTextTurnAsync(update, senderUserId, account, activePatient, currentAge, trainerRoute, trainerScope, trimmedText, detectedLocale, nowUtc, ct)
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
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        IReadOnlySet<string> knownPatientNames = await ResolveKnownPatientNamesAsync(account.UserId, activePatient, ct)
            .ConfigureAwait(false);

        if (!ExertionalRedFlagDetector.Detect(trimmedText).IsTriggered && WorkoutFeedbackParser.Parse(trimmedText).IsSuccess)
        {
            WorkoutLogSummaryDto? logged = await _trainerOrchestrator
                .LogWorkoutFeedbackAsync(trainerScope, trimmedText, routineId: null, knownPatientNames, ct)
                .ConfigureAwait(false);

            if (logged is not null)
            {
                await SendLoggedWorkoutConfirmationCardAsync(account, activePatient, update.ChatId, trainerRoute.MessageThreadId, logged, detectedLocale, nowUtc, ct)
                    .ConfigureAwait(false);
                return;
            }
        }

        string headerLine = BotLocalizedTextCatalog.FormatPatientContextHeader(detectedLocale, activePatient, currentAge, TopicPurpose.PersonalTrainer);
        IElicitationBridge elicitationBridge = _elicitationCoordinator.CreateScopedBridge(_transport, update.ChatId, trainerRoute.MessageThreadId, senderUserId, headerLine);

        PersonalTrainerTurnResultDto turnResult = await _trainerOrchestrator
            .ExecuteTurnAsync(trainerScope, trimmedText, elicitationBridge, knownPatientNames, ct)
            .ConfigureAwait(false);

        await SendPersonalTrainerTurnResultAsync(account, activePatient, currentAge, update.ChatId, trainerRoute.MessageThreadId, turnResult, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal /trainer subcommand router.")]
    private async Task DispatchTrainerSlashSubcommandAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        SqliteTrainerPatientScope trainerScope,
        string subArgs,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (subArgs.StartsWith("goal", StringComparison.OrdinalIgnoreCase))
        {
            await HandleTrainerGoalSubcommandAsync(update, activePatient, trainerScope, subArgs, detectedLocale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (subArgs.StartsWith("routine", StringComparison.OrdinalIgnoreCase))
        {
            await HandleTrainerRoutineSubcommandAsync(update, senderUserId, account, activePatient, trainerScope, subArgs, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        if (subArgs.StartsWith("progress", StringComparison.OrdinalIgnoreCase))
        {
            string exerciseArg = subArgs.Length == 8 ? string.Empty : subArgs[8..].Trim();
            await RenderAndSendTrainerProgressChartAsync(account, activePatient, update.ChatId, update.MessageThreadId, exerciseArg, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        await HandleTrainerStartCommandAsync(update, account, activePatient, detectedLocale, nowUtc, ct).ConfigureAwait(false);
    }

    private async Task HandleTrainerGoalSubcommandAsync(
        BotInboundUpdate update,
        PatientProfile activePatient,
        SqliteTrainerPatientScope trainerScope,
        string subArgs,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string goalRest = subArgs.Length == 4 ? string.Empty : subArgs[4..].Trim();
        if (TryParseInlineTrainerGoalRequest(goalRest, nowUtc, out SetTrainingGoalRequestDto? inlineReq) && inlineReq is not null)
        {
            TrainingGoalDto savedGoal = await SetGoalViaOrchestratorOrScopeAsync(activePatient, trainerScope, inlineReq, ct).ConfigureAwait(false);
            await SendTrainerGoalSavedCardAsync(update.ChatId, update.MessageThreadId, activePatient, savedGoal, detectedLocale, ct).ConfigureAwait(false);
            return;
        }

        TrainerGoalWizardState wizard = _stateStore.StartTrainerGoalWizard(update.ChatId, update.MessageThreadId);
        await PromptTrainerGoalWizardStepAsync(update.ChatId, update.MessageThreadId, wizard, detectedLocale, messageIdToEdit: null, ct).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal /trainer routine orchestrator invoker.")]
    private async Task HandleTrainerRoutineSubcommandAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        SqliteTrainerPatientScope trainerScope,
        string subArgs,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ExactClinicalAge currentAge = activePatient.GetCurrentAge(_timeProvider);
        string headerLine = BotLocalizedTextCatalog.FormatPatientContextHeader(detectedLocale, activePatient, currentAge, TopicPurpose.PersonalTrainer);
        IElicitationBridge elicitationBridge = _elicitationCoordinator.CreateScopedBridge(_transport, update.ChatId, update.MessageThreadId, senderUserId, headerLine);
        IReadOnlySet<string> knownPatientNames = await ResolveKnownPatientNamesAsync(account.UserId, activePatient, ct)
            .ConfigureAwait(false);

        string routinePrompt = subArgs.Length > 7 ? subArgs[7..].Trim() : BuildDefaultRoutinePrompt(detectedLocale);
        PersonalTrainerTurnResultDto routineResult = await _trainerOrchestrator
            .ExecuteTurnAsync(trainerScope, routinePrompt, elicitationBridge, knownPatientNames, ct)
            .ConfigureAwait(false);

        await SendPersonalTrainerTurnResultAsync(account, activePatient, currentAge, update.ChatId, update.MessageThreadId, routineResult, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
    }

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

        if (data.StartsWith("tgoal:", StringComparison.Ordinal))
        {
            await HandleTrainerGoalCallbackAsync(update, account, patient, route, data, locale, nowUtc, ct).ConfigureAwait(false);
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

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal trainer goal callback dispatcher.")]
    private async Task HandleTrainerGoalCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        PatientProfile patient,
        TopicPatientRouteRecord route,
        string data,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        _ = patient;
        if (string.Equals(data, "tgoal:start", StringComparison.Ordinal))
        {
            TrainerGoalWizardState started = _stateStore.StartTrainerGoalWizard(update.ChatId, route.MessageThreadId);
            await PromptTrainerGoalWizardStepAsync(update.ChatId, route.MessageThreadId, started, locale, messageIdToEdit: null, ct).ConfigureAwait(false);
            return;
        }

        TrainerGoalWizardState? wizard = _stateStore.TryGetTrainerGoalWizard(update.ChatId, route.MessageThreadId);
        string[] parts = data.Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (wizard is null || parts.Length < 3)
        {
            return;
        }

        if (string.Equals(parts[1], "defsum", StringComparison.Ordinal))
        {
            string defaultSummary = BotLocalizedTextCatalog.GoalDisplayLabel(locale, wizard.GoalType ?? TrainingGoalType.GeneralFitness);
            await CompleteTrainerGoalWizardWithSummaryAsync(update, account, wizard, locale, defaultSummary, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        if (ApplyTrainerGoalStepMutation(wizard, parts[1], parts[2]))
        {
            await PromptTrainerGoalWizardStepAsync(update.ChatId, route.MessageThreadId, wizard, locale, update.MessageId, ct).ConfigureAwait(false);
        }
    }

    private static bool ApplyTrainerGoalStepMutation(TrainerGoalWizardState wizard, string stepKey, string valueToken)
    {
        switch (stepKey)
        {
            case "type" when int.TryParse(valueToken, NumberStyles.None, CultureInfo.InvariantCulture, out int enumVal)
                             && Enum.IsDefined((TrainingGoalType)enumVal):
                wizard.GoalType = (TrainingGoalType)enumVal;
                return true;

            case "days" when int.TryParse(valueToken, NumberStyles.None, CultureInfo.InvariantCulture, out int days)
                             && days is >= 1 and <= 7:
                wizard.DaysPerWeek = days;
                return true;

            case "mins" when int.TryParse(valueToken, NumberStyles.None, CultureInfo.InvariantCulture, out int mins)
                             && mins is >= 15 and <= 240:
                wizard.SessionMinutes = mins;
                return true;

            case "eq" when int.TryParse(valueToken, NumberStyles.None, CultureInfo.InvariantCulture, out int eqIdx)
                           && eqIdx >= 0
                           && eqIdx < _canonicalEquipmentOptions.Length:
                string item = _canonicalEquipmentOptions[eqIdx];
                if (!wizard.SelectedEquipment.Remove(item))
                {
                    wizard.SelectedEquipment.Add(item);
                }

                return true;

            case "eqok":
                if (wizard.SelectedEquipment.Count == 0)
                {
                    wizard.SelectedEquipment.Add("bodyweight_pullup");
                }

                wizard.EquipmentConfirmed = true;
                return true;

            default:
                return false;
        }
    }

    private async Task PromptTrainerGoalWizardStepAsync(
        long chatId,
        int threadId,
        TrainerGoalWizardState wizard,
        string locale,
        int? messageIdToEdit,
        CancellationToken ct)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        (string text, List<IReadOnlyList<BotInlineButton>> rows) = BuildTrainerGoalWizardPrompt(wizard, normalized);

        if (messageIdToEdit.HasValue)
        {
            await _transport.EditMessageTextAsync(chatId, messageIdToEdit.Value, text, rows, ct).ConfigureAwait(false);
            return;
        }

        _ = await _transport.SendTextMessageAsync(chatId, threadId, text, rows, protectContent: true, ct: ct).ConfigureAwait(false);
    }

    private static (string Text, List<IReadOnlyList<BotInlineButton>> Rows) BuildTrainerGoalWizardPrompt(
        TrainerGoalWizardState wizard,
        string normalized)
    {
        if (!wizard.GoalType.HasValue)
        {
            List<IReadOnlyList<BotInlineButton>> typeRows = Enum.GetValues<TrainingGoalType>()
                .Select(gt => (IReadOnlyList<BotInlineButton>)[new BotInlineButton(BotLocalizedTextCatalog.GoalDisplayLabel(normalized, gt), $"tgoal:type:{((int)gt).ToString(CultureInfo.InvariantCulture)}")])
                .ToList();
            return ("🎯 Step 1/5 — Select primary training goal:", typeRows);
        }

        if (!wizard.DaysPerWeek.HasValue)
        {
            List<IReadOnlyList<BotInlineButton>> dayRows =
            [
                [new BotInlineButton("2d", "tgoal:days:2"), new BotInlineButton("3d", "tgoal:days:3"), new BotInlineButton("4d", "tgoal:days:4"), new BotInlineButton("5d", "tgoal:days:5"), new BotInlineButton("6d", "tgoal:days:6")],
                [new BotInlineButton("1d", "tgoal:days:1"), new BotInlineButton("7d", "tgoal:days:7")],
            ];
            return ("🎯 Step 2/5 — Training days per week:", dayRows);
        }

        if (!wizard.SessionMinutes.HasValue)
        {
            List<IReadOnlyList<BotInlineButton>> minRows =
            [
                [new BotInlineButton("30 min", "tgoal:mins:30"), new BotInlineButton("45 min", "tgoal:mins:45"), new BotInlineButton("60 min", "tgoal:mins:60")],
                [new BotInlineButton("90 min", "tgoal:mins:90"), new BotInlineButton("120 min", "tgoal:mins:120")],
            ];
            return ("🎯 Step 3/5 — Session duration (15–240 min):", minRows);
        }

        if (!wizard.EquipmentConfirmed)
        {
            List<IReadOnlyList<BotInlineButton>> eqRows = [];
            for (int i = 0; i < _canonicalEquipmentOptions.Length; i++)
            {
                string eq = _canonicalEquipmentOptions[i];
                string mark = wizard.SelectedEquipment.Contains(eq) ? "☑️" : "⬜";
                eqRows.Add([new BotInlineButton($"{mark} {eq}", $"tgoal:eq:{i.ToString(CultureInfo.InvariantCulture)}")]);
            }

            eqRows.Add([new BotInlineButton("✔️ Confirm Equipment", "tgoal:eqok:1")]);
            return ("🎯 Step 4/5 — Select equipment and tap Confirm:", eqRows);
        }

        return ("🎯 Step 5/5 — Reply with target summary notes or tap default:", [[new BotInlineButton("⏭ Use Default Summary", "tgoal:defsum:1")]]);
    }

    private async Task CompleteTrainerGoalWizardWithSummaryAsync(
        BotInboundUpdate update,
        AccountRecord account,
        TrainerGoalWizardState wizard,
        string locale,
        string summaryText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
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

        _stateStore.ClearTrainerGoalWizard(update.ChatId, update.MessageThreadId);

        SqliteTrainerPatientScope trainerScope = CreateTrainerScope(
            account.UserId,
            patient,
            update.ChatId,
            route.MessageThreadId,
            locale);

        string cleanSummary = summaryText.Length > 500 ? summaryText[..500] : summaryText;
        SetTrainingGoalRequestDto request = new(
            GoalType: wizard.GoalType ?? TrainingGoalType.GeneralFitness,
            TargetSummary: cleanSummary,
            TargetWeightKg: null,
            DaysPerWeek: wizard.DaysPerWeek ?? 3,
            SessionMinutes: wizard.SessionMinutes ?? 60,
            AvailableEquipment: wizard.SelectedEquipment.Count > 0 ? wizard.SelectedEquipment.OrderBy(static s => s, StringComparer.Ordinal).ToArray() : ["bodyweight_pullup"],
            RequestedAtUtc: nowUtc);

        TrainingGoalDto savedGoal = await SetGoalViaOrchestratorOrScopeAsync(patient, trainerScope, request, ct).ConfigureAwait(false);
        await SendTrainerGoalSavedCardAsync(update.ChatId, route.MessageThreadId, patient, savedGoal, locale, ct).ConfigureAwait(false);
    }

    private async Task<TrainingGoalDto> SetGoalViaOrchestratorOrScopeAsync(
        PatientProfile activePatient,
        SqliteTrainerPatientScope trainerScope,
        SetTrainingGoalRequestDto request,
        CancellationToken ct)
    {
        IReadOnlySet<string> knownPatientNames = await ResolveKnownPatientNamesAsync(
            trainerScope.ExecutionScope.UserId,
            activePatient,
            ct).ConfigureAwait(false);
        TrainingGoalDto? viaOrchestrator = await _trainerOrchestrator
            .SetTrainingGoalAsync(trainerScope, request, knownPatientNames, ct)
            .ConfigureAwait(false);
        return viaOrchestrator ?? await trainerScope.SetTrainingGoalAsync(request, ct).ConfigureAwait(false);
    }

    private async Task SendTrainerGoalSavedCardAsync(
        long chatId,
        int threadId,
        PatientProfile patient,
        TrainingGoalDto goal,
        string locale,
        CancellationToken ct)
    {
        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string disclaimer = SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, age.IsPediatric);
        string equipment = goal.AvailableEquipment.Count == 0 ? "bodyweight" : string.Join(", ", goal.AvailableEquipment);

        string card = string.Create(
            CultureInfo.InvariantCulture,
            $"✅ {patient.DisplayName} · Training Goal Saved\n• Goal: {BotLocalizedTextCatalog.GoalDisplayLabel(normalized, goal.GoalType)}\n• Schedule: {goal.DaysPerWeek}d/week × {goal.SessionMinutes} min\n• Equipment: {equipment}\n• Summary: {goal.TargetSummary}\n\nNext: send /trainer routine to generate your diary-grounded routine.\n\n{disclaimer}");

        _ = await _transport.SendTextMessageAsync(chatId, threadId, card, protectContent: true, ct: ct).ConfigureAwait(false);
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
        string cardText = FormatWorkoutConfirmationText(patient, age, logged, normalized);

        WorkoutSetRecordDto? primarySet = logged.LoggedSession.Sets.Count > 0 ? logged.LoggedSession.Sets[0] : null;
        if (primarySet is null)
        {
            _ = await _transport.SendTextMessageAsync(chatId, threadId, cardText, protectContent: true, ct: ct).ConfigureAwait(false);
            return;
        }

        WorkoutSetCallbackTarget target = new(
            account.UserId, patient.PatientId, chatId, threadId, ConfirmationMessageId: null,
            primarySet.WorkoutSetId, primarySet.ExerciseDisplayName, primarySet.Reps, primarySet.LoadKg,
            ComputeDefaultExpiry(nowUtc));
        string token = _stateStore.RegisterWorkoutSetTarget(target);
        IReadOnlyList<IReadOnlyList<BotInlineButton>> buttons = BuildWorkoutActionButtons(normalized, token);

        int messageId = await _transport.SendTextMessageAsync(chatId, threadId, cardText, buttons, protectContent: true, ct: ct)
            .ConfigureAwait(false);
        _stateStore.AttachConfirmationMessageId(token, messageId);
    }

    private static string FormatWorkoutConfirmationText(
        PatientProfile patient,
        ExactClinicalAge age,
        WorkoutLogSummaryDto logged,
        string normalizedLocale)
    {
        StringBuilder sb = new();
        sb.AppendLine(BotLocalizedTextCatalog.FormatPatientContextHeader(normalizedLocale, patient, age, TopicPurpose.PersonalTrainer));
        if (!string.IsNullOrWhiteSpace(logged.LocalizedSummaryMessage))
        {
            sb.AppendLine(logged.LocalizedSummaryMessage);
        }
        else
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"• Session Tonnage: {logged.TotalSessionTonnageKg:0.0} kg");
            if (logged.TopConsensusE1RmKg is decimal topE1Rm && !age.IsPediatric)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"• Est. 1RM (e1RM): {topE1Rm:0.0} kg");
            }
        }

        sb.AppendLine();
        sb.Append(string.IsNullOrWhiteSpace(logged.DisclaimerText)
            ? SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalizedLocale, age.IsPediatric)
            : logged.DisclaimerText);
        return sb.ToString();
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
                LanguageMirroringService.RussianLocale => $"✏️ Редактирование подхода ({target.ExerciseDisplayName}): отправьте новые повторения и вес, например `10 82.5` или `10x82.5kg RPE 8`:",
                LanguageMirroringService.CzechLocale => $"✏️ Úprava série ({target.ExerciseDisplayName}): zadejte nová opakování a váhu, např. `10 82.5` nebo `10x82.5kg RPE 8`:",
                _ => $"✏️ Edit Set ({target.ExerciseDisplayName}): reply with updated reps and load (e.g., `10 82.5` or `10x82.5kg RPE 8`):",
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
                LanguageMirroringService.RussianLocale => $"⚠️ Отметка боли ({target.ExerciseDisplayName}): укажите локализацию, выраженность (1–10) и описание (например: `поясница | 5 | тянущая боль в нижней точке`):",
                LanguageMirroringService.CzechLocale => $"⚠️ Zaznamenání bolesti ({target.ExerciseDisplayName}): uveďte místo, intenzitu (1–10) a poznámku (např. `bedra | 5 | tah ve spodní pozici`):",
                _ => $"⚠️ Flag Pain ({target.ExerciseDisplayName}): reply with location, severity (1–10), and notes (e.g., `lower back | 5 | tight pull at bottom`):",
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

        string updatedCardText = FormatUpdatedSetCardText(target.ExerciseDisplayName, patient.GetCurrentAge(_timeProvider), updated, trimmedText, locale);
        if (target.ConfirmationMessageId is int cardMsgId)
        {
            await _transport.EditMessageTextAsync(update.ChatId, cardMsgId, updatedCardText, inlineKeyboard: null, ct: ct).ConfigureAwait(false);
            return;
        }

        _ = await _transport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, updatedCardText, ct: ct).ConfigureAwait(false);
    }

    private static string FormatUpdatedSetCardText(
        string exerciseDisplayName,
        ExactClinicalAge age,
        WorkoutSetUpdatedDto updated,
        string rawInput,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        StringBuilder sb = new();
        sb.AppendLine(CultureInfo.InvariantCulture, $"✅ {exerciseDisplayName} — Set Updated");
        sb.AppendLine(CultureInfo.InvariantCulture, $"• {updated.UpdatedSet.Reps} reps @ {(updated.UpdatedSet.LoadKg ?? 0m):0.0} kg | Session Tonnage: {updated.UpdatedSessionTonnageKg:0.0} kg");

        if (updated.UpdatedSet.EstimatedOneRepMaxKg is decimal updatedE1Rm && !age.IsPediatric)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"• Recomputed e1RM: {updatedE1Rm:0.0} kg");
        }

        if (updated.UpdatedSet.PainFlag)
        {
            string sevText = updated.UpdatedSet.PainSeverity?.ToString(CultureInfo.InvariantCulture) ?? "?";
            sb.AppendLine(CultureInfo.InvariantCulture, $"• ⚠️ Pain Flagged: {updated.UpdatedSet.PainLocation ?? "unspecified"} (severity {sevText}/10)");
        }

        ExertionalRedFlagDetectionResult redFlag = ExertionalRedFlagDetector.Detect(rawInput);
        if (redFlag.IsTriggered)
        {
            sb.AppendLine();
            sb.AppendLine(SafetyDisclaimers.GetExertionalStopBanner(normalized, redFlag.TriggerCodes));
        }

        return sb.ToString().TrimEnd();
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal trainer turn result presenter.")]
    private async Task SendPersonalTrainerTurnResultAsync(
        AccountRecord account,
        PatientProfile patient,
        ExactClinicalAge currentAge,
        long chatId,
        int threadId,
        PersonalTrainerTurnResultDto result,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (result.LoggedWorkout is WorkoutLogSummaryDto loggedWorkout && result.VerifiedRoutineProposal is null)
        {
            await SendLoggedWorkoutConfirmationCardAsync(account, patient, chatId, threadId, loggedWorkout, locale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        string formatted = FormatTrainerCoachingAndRoutineText(patient, currentAge, result, locale);
        _ = await _transport.SendTextMessageAsync(chatId, threadId, formatted, protectContent: true, ct: ct).ConfigureAwait(false);
    }

    private static string FormatTrainerCoachingAndRoutineText(
        PatientProfile patient,
        ExactClinicalAge currentAge,
        PersonalTrainerTurnResultDto result,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        StringBuilder sb = new();
        sb.AppendLine(BotLocalizedTextCatalog.FormatPatientContextHeader(normalized, patient, currentAge, TopicPurpose.PersonalTrainer));

        if (result.ExertionalRedFlags.IsTriggered || result.VerifiedRoutineProposal?.ExertionalRedFlagStopTriggered == true)
        {
            sb.AppendLine();
            sb.AppendLine(result.VerifiedRoutineProposal?.ExertionalRedFlagEscalationMessage
                ?? SafetyDisclaimers.GetExertionalStopBanner(normalized, result.ExertionalRedFlags.TriggerCodes));
            sb.AppendLine();
            sb.Append(SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, currentAge.IsPediatric));
            return sb.ToString();
        }

        if (!string.IsNullOrWhiteSpace(result.CoachingMessageLocalized))
        {
            sb.AppendLine();
            sb.AppendLine(result.CoachingMessageLocalized);
        }

        if (result.VerifiedRoutineProposal is TrainingRoutineProposalDto proposal && proposal.WorkoutDays.Count > 0)
        {
            AppendVerifiedRoutineProposal(sb, proposal);
        }

        sb.AppendLine();
        sb.Append(string.IsNullOrWhiteSpace(result.DisclaimerText)
            ? SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, currentAge.IsPediatric)
            : result.DisclaimerText);
        return sb.ToString();
    }

    private static void AppendVerifiedRoutineProposal(StringBuilder sb, TrainingRoutineProposalDto proposal)
    {
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"📋 {proposal.Title} ({proposal.AnalyzedSessionCount} diary sessions reviewed)");
        foreach (string constraintNote in proposal.AppliedMedicalConstraintNotes)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"🛡️ {constraintNote}");
        }

        foreach (PrescribedWorkoutDayDto day in proposal.WorkoutDays)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{day.DayTitleLocalized}]");
            foreach (PrescribedExerciseDto ex in day.Exercises)
            {
                string loadNote = ex.TargetLoadKg is decimal kg ? string.Create(CultureInfo.InvariantCulture, $" @ {kg:0.0} kg") : string.Empty;
                string rpeNote = ex.TargetRpe is decimal rpe ? string.Create(CultureInfo.InvariantCulture, $" (RPE {rpe:0.0})") : string.Empty;
                sb.AppendLine(CultureInfo.InvariantCulture, $"• {ex.LocalizedDisplayName}: {ex.Sets} × {ex.TargetRepsMin}–{ex.TargetRepsMax}{loadNote}{rpeNote}");
            }
        }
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
        (TrainingDiaryAnalysisDto diaryAnalysis, List<PersistedWorkoutSessionSnapshot> capturedSessions) =
            await LoadTrainerChartAnalysisAndSnapshotsAsync(account.UserId, patient, chatId, threadId, locale, ct).ConfigureAwait(false);

        ExactClinicalAge age = ExactClinicalAge.FromBirthDate(patient.DateOfBirth, nowUtc);
        string normalizedLocale = LanguageMirroringService.NormalizeLocale(locale);
        (string resolvedCode, MovementPattern? pattern, List<TrainingProgressionPointDto> points) = BuildTrainerProgressionPoints(
            capturedSessions, diaryAnalysis, rawExerciseFilter, age.IsPediatric);

        if (points.Count == 0)
        {
            await SendEmptyTrainerProgressNoticeAsync(chatId, threadId, normalizedLocale, ct).ConfigureAwait(false);
            return;
        }

        TrainingProgressionChartSpecDto spec = CreateTrainerChartSpec(patient, age, resolvedCode, pattern, points, normalizedLocale);
        ReadOnlyMemory<byte> pngBytes = await _trainerChartRenderer.RenderProgressionChartPngAsync(spec, ct).ConfigureAwait(false);
        List<IReadOnlyList<BotInlineButton>> quickPickRows = BuildTrainerExerciseQuickPicks(diaryAnalysis);

        string disclaimer = SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalizedLocale, age.IsPediatric);
        string caption = string.Create(
            CultureInfo.InvariantCulture,
            $"📈 {patient.DisplayName} · {resolvedCode} ({points.Count} session(s) | 7d Tonnage: {diaryAnalysis.Acute7DayTonnageKg:0.0} kg)\n{disclaimer}");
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
            userId, patient.PatientId, patient.Relationship, chatId, threadId,
            patient.DateOfBirth, patient.SexAtBirth, locale);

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
            LanguageMirroringService.RussianLocale => "ℹ️ В дневнике тренировок пока нет записанных сессий для построения графика прогресса.",
            LanguageMirroringService.CzechLocale => "ℹ️ V tréninkovém deníku zatím nejsou žádné záznamy pro vykreslení grafu.",
            _ => "ℹ️ No logged workout sessions were found yet to render a progression chart.",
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
        bool suppressOneRm = age.IsPediatric || points.All(static p => !p.EstimatedOneRepMaxKg.HasValue);
        string xAxis = string.Equals(normalizedLocale, LanguageMirroringService.RussianLocale, StringComparison.Ordinal) ? "Дата" : "Date";
        return new TrainingProgressionChartSpecDto(
            ExerciseCode: resolvedCode,
            MovementPattern: pattern,
            TitleLocalized: $"Training Progression — {resolvedCode}",
            SubtitleLocalized: $"{patient.DisplayName} ({age.Years.ToString(CultureInfo.InvariantCulture)}y · {age.Mode})",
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
                quickPickRows.Add([new BotInlineButton($"📊 {exProg.ExerciseDisplayName}", callback)]);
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
        ExactClinicalAge age = ExactClinicalAge.FromBirthDate(scope.DateOfBirth, asOfUtc);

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
                    LatestEstimatedOneRepMaxKg: age.IsPediatric ? null : last.EstimatedOneRepMaxKg,
                    PreviousEstimatedOneRepMaxKg: null,
                    EstimatedOneRepMaxDeltaKg: null,
                    MeanWorkingRpe: last.Rpe,
                    HasActivePainFlag: g.Any(static x => x.PainFlag),
                    GuardCodes: age.IsPediatric ? ["PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN"] : []);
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
            detectedTurnLanguage: detectedLocale);

        return new SqliteTrainerPatientScope(execScope, _connectionFactory, _timeProvider);
    }

    private static string FormatTrainerWelcomeOrStatusCard(
        PatientProfile patient,
        ExactClinicalAge age,
        TrainingGoalDto? activeGoal,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(normalized, patient, age, TopicPurpose.PersonalTrainer);
        string disclaimer = SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, age.IsPediatric);

        string goalSection = activeGoal is null
            ? (normalized switch
            {
                LanguageMirroringService.RussianLocale => "Цель тренировок ещё не задана. Нажмите кнопку ниже или отправьте /trainer goal.",
                LanguageMirroringService.CzechLocale => "Tréninkový cíl zatím není nastaven. Klepněte na tlačítko níže nebo odešlete /trainer goal.",
                _ => "No active training goal set yet. Tap below or send /trainer goal.",
            })
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Active Goal: {BotLocalizedTextCatalog.GoalDisplayLabel(normalized, activeGoal.GoalType)} ({activeGoal.DaysPerWeek}d/wk × {activeGoal.SessionMinutes}m — {activeGoal.TargetSummary})");

        return $"{header}\n{goalSection}\n\n{disclaimer}";
    }

    private static (string EditLabel, string PainLabel) WorkoutActionLabels(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => ("✏️ Изменить подход", "⚠️ Отметить боль"),
            LanguageMirroringService.CzechLocale => ("✏️ Upravit sérii", "⚠️ Nahlásit bolest"),
            _ => ("✏️ Edit Set", "⚠️ Flag Pain"),
        };

    private static string BuildDefaultRoutinePrompt(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Составь следующую безопасную программу тренировок на основе дневника и медицинского профиля.",
            LanguageMirroringService.CzechLocale => "Sestav další bezpečný tréninkový plán podle deníku a zdravotního profilu.",
            _ => "Generate the next safe, diary-grounded workout routine for my active training goal.",
        };

    internal static bool TryParseInlineTrainerGoalRequest(
        string rawArgs,
        DateTimeOffset nowUtc,
        out SetTrainingGoalRequestDto? request)
    {
        request = null;
        if (string.IsNullOrWhiteSpace(rawArgs))
        {
            return false;
        }

        string[] tokens = rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length < 3 || !TryParseGoalTypeToken(tokens[0], out TrainingGoalType goalType))
        {
            return false;
        }

        if (!int.TryParse(tokens[1], NumberStyles.None, CultureInfo.InvariantCulture, out int days) || days is < 1 or > 7)
        {
            return false;
        }

        if (!int.TryParse(tokens[2], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) || minutes is < 15 or > 240)
        {
            return false;
        }

        string summary = tokens.Length > 3
            ? string.Join(' ', tokens[3..])
            : $"Target {goalType} ({days.ToString(CultureInfo.InvariantCulture)}d/wk)";

        request = new SetTrainingGoalRequestDto(
            GoalType: goalType,
            TargetSummary: summary.Length > 500 ? summary[..500] : summary,
            TargetWeightKg: null,
            DaysPerWeek: days,
            SessionMinutes: minutes,
            AvailableEquipment: ["barbell_rack", "dumbbells"],
            RequestedAtUtc: nowUtc);
        return true;
    }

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

    private static bool TryParseGoalTypeToken(string raw, out TrainingGoalType goalType)
    {
        string normalized = raw.Trim().ToUpperInvariant().Replace('-', '_');
        switch (normalized)
        {
            case "HYPERTROPHY":
                goalType = TrainingGoalType.Hypertrophy;
                return true;
            case "WEIGHT_GAIN_HYPERTROPHY" or "WEIGHT_GAIN":
                goalType = TrainingGoalType.WeightGainHypertrophy;
                return true;
            case "STRENGTH":
                goalType = TrainingGoalType.Strength;
                return true;
            case "FAT_LOSS":
                goalType = TrainingGoalType.FatLoss;
                return true;
            case "BODY_RECOMPOSITION" or "RECOMP":
                goalType = TrainingGoalType.BodyRecomposition;
                return true;
            case "ENDURANCE":
                goalType = TrainingGoalType.Endurance;
                return true;
            case "REHAB_MOBILITY" or "MOBILITY":
                goalType = TrainingGoalType.RehabMobility;
                return true;
            case "GENERAL_FITNESS" or "FITNESS":
                goalType = TrainingGoalType.GeneralFitness;
                return true;
            default:
                goalType = default;
                return false;
        }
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
