using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Security;
using static AiMedical.Bot.Host.Routing.BotSessionStateStore;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private static readonly DateOnly _unconfirmedSelfPlaceholderDob = new(1980, 1, 1);

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Post-redemption error boundary logs redacted diagnostics and sends a calm error message instead of leaving a newly bound user in silence.")]
    private async Task RedeemStartTokenAndBeginOnboardingAsync(
        BotInboundUpdate update,
        long senderUserId,
        string candidateToken,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ReadOnlyMemory<byte> tokenSha256 = InviteTokenGenerator.ComputeSha256Digest(candidateToken);
        Guid bindingId = UuidV7.NewUuidV7(nowUtc);

        InviteRedemptionResult redemption = await _controlPlane.RedeemInviteAtomicallyAsync(
            tokenSha256,
            bindingId,
            senderUserId,
            update.ChatId,
            nowUtc,
            ct).ConfigureAwait(false);

        if (redemption.Status != InviteRedemptionStatus.Redeemed || redemption.Account is null)
        {
            _stateStore.RecordFailedInviteAttempt(senderUserId, nowUtc);
            return;
        }

        if (update.MessageId is int startMessageId)
        {
            await _transport.DeleteMessageIfPossibleAsync(update.ChatId, startMessageId, ct).ConfigureAwait(false);
        }

        AccountRecord account = redemption.Account;
        string initialLocale = LanguageMirroringService.NormalizeLocale(
            update.SenderLanguageCode ?? account.PreferredLanguageTag);

        try
        {
            _ = await ActivateAndProvisionSelfPersonasAsync(
                update.ChatId,
                account,
                initialLocale,
                sendRootDirectoryMessage: true,
                nowUtc,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogUpdateHandlingFailure(_logger, update.UpdateId, ex.GetType().Name, _secretRedactor.RedactException(ex));
            await TrySendAuthorizedTurnErrorReplyAsync(update, initialLocale, ct).ConfigureAwait(false);
        }
    }

    private async Task<(AccountRecord ActivatedAccount, bool ShouldContinueDispatch)> AutoCompletePendingOnboardingAccountAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string trimmedText = update.Text?.Trim() ?? string.Empty;
        if (update.MessageId is int msgId && TryExtractStartToken(trimmedText, out _))
        {
            await _transport.DeleteMessageIfPossibleAsync(update.ChatId, msgId, ct).ConfigureAwait(false);
        }

        bool isLegacyOnboardingCallback = !string.IsNullOrWhiteSpace(update.CallbackData)
            && update.CallbackData.StartsWith("onb:", StringComparison.Ordinal);
        if (isLegacyOnboardingCallback && !string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        bool isStartOrTopicsOnly = update.DocumentAttachment is null
            && (string.IsNullOrWhiteSpace(trimmedText)
                || StartsWithCommand(trimmedText, "/start")
                || IsCommandMatch(trimmedText, "/topics"));
        bool shouldContinueDispatch = !isLegacyOnboardingCallback
            && (update.DocumentAttachment is not null
                || !string.IsNullOrWhiteSpace(update.CallbackData)
                || !isStartOrTopicsOnly);

        AccountRecord activated = await ActivateAndProvisionSelfPersonasAsync(
            update.ChatId,
            account,
            detectedLocale,
            sendRootDirectoryMessage: !shouldContinueDispatch,
            nowUtc,
            ct).ConfigureAwait(false);

        return (activated, shouldContinueDispatch);
    }

    private async Task<AccountRecord> ActivateAndProvisionSelfPersonasAsync(
        long chatId,
        AccountRecord account,
        string locale,
        bool sendRootDirectoryMessage,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string normalizedLocale = LanguageMirroringService.NormalizeLocale(locale);
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        PatientProfile persistedSelf = await EnsureOrCreateUnconfirmedSelfProfileAsync(account, nowUtc, ct)
            .ConfigureAwait(false);

        (int generalistThreadId, string generalistTitle, bool createdNewGeneralist) = await EnsureOrCreateGeneralistForumTopicIdAsync(
            chatId,
            account.UserId,
            persistedSelf,
            ct).ConfigureAwait(false);

        (AccountRecord activatedAccount, _) = await _controlPlane.ActivateAccountOnboardingAsync(
            new ActivateAccountOnboardingRequest(
                UserId: account.UserId,
                SelfPatientId: persistedSelf.PatientId,
                GeneralRouteId: UuidV7.NewUuidV7(nowUtc),
                TelegramChatId: chatId,
                PreferredLanguageTag: normalizedLocale,
                ActivatedAtUtc: nowUtc,
                ClinicalMessageThreadId: generalistThreadId),
            ct).ConfigureAwait(false);

        if (createdNewGeneralist)
        {
            ExactClinicalAge age = persistedSelf.GetCurrentAge(_timeProvider);
            await SendAndPinGeneralistWelcomeAsync(chatId, generalistThreadId, persistedSelf, age, normalizedLocale, ct)
                .ConfigureAwait(false);
        }

        List<(string Title, int ThreadId)> provisionedTopics = [(generalistTitle, generalistThreadId)];
        await ProvisionSecondaryOnboardingSpecialistTopicsAsync(
            chatId,
            account.UserId,
            persistedSelf,
            normalizedLocale,
            nowUtc,
            provisionedTopics,
            ct).ConfigureAwait(false);

        if (sendRootDirectoryMessage)
        {
            await SendTopicsWorkspaceHubAsync(chatId, messageThreadId: 0, account.UserId, persistedSelf, normalizedLocale, ct)
                .ConfigureAwait(false);
        }

        return activatedAccount;
    }

    private async Task SendTopicsWorkspaceHubAsync(
        long chatId,
        int messageThreadId,
        Guid userId,
        PatientProfile selfProfile,
        string locale,
        CancellationToken ct)
    {
        IReadOnlyList<TopicPatientRouteRecord> routes = await _controlPlane
            .ListTopicRoutesByUserAsync(userId, ct)
            .ConfigureAwait(false);
        IReadOnlyList<ManagedSpecialistBotRecord> managedBots = await _controlPlane
            .ListManagedSpecialistBotsAsync(userId, activeOnly: true, ct)
            .ConfigureAwait(false);
        BotIdentityDto? coordinator = await ResolveCoordinatorIdentityAsync(ct).ConfigureAwait(false);

        (string markdown, IReadOnlyList<IReadOnlyList<BotInlineButton>> keyboard) = RichMessageFormatter.BuildTopicsHubCard(
            coordinator?.Username ?? string.Empty,
            selfProfile,
            routes,
            managedBots,
            coordinator?.CanManageBots ?? false,
            locale);

        _ = await ActiveTransport
            .SendRichMessageAsync(chatId, messageThreadId, markdown, keyboard.Count > 0 ? keyboard : null, protectContent: true, ct)
            .ConfigureAwait(false);
    }

    private async Task<(int ThreadId, string Title, bool CreatedNew)> EnsureOrCreateGeneralistForumTopicIdAsync(
        long chatId,
        Guid userId,
        PatientProfile selfProfile,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? existingClinical = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(userId, selfProfile.PatientId, TopicPurpose.Clinical, ct)
            .ConfigureAwait(false);

        SpecialistPersonaDescriptor descriptor = SpecialistPersonaRegistry.GetByPurpose(TopicPurpose.Clinical);
        string generalistTitle = descriptor.FormatTopicTitle(selfProfile);
        if (existingClinical is { RouteStatus: TopicRouteStatus.Active, MessageThreadId: > 0 })
        {
            return (existingClinical.MessageThreadId, generalistTitle, false);
        }

        int generalistThreadId = await ActiveTransport
            .CreateForumTopicAsync(chatId, generalistTitle, descriptor.TopicIconColor, ct)
            .ConfigureAwait(false);
        if (generalistThreadId <= 0)
        {
            throw new InvalidOperationException("CreateForumTopicAsync must return a positive MessageThreadId (> 0) for the General Physician Forum Topic.");
        }

        return (generalistThreadId, generalistTitle, true);
    }

    private async Task<PatientProfile> EnsureOrCreateUnconfirmedSelfProfileAsync(
        AccountRecord account,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        IReadOnlyList<PatientProfile> existingPatients = await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false);
        PatientProfile? existingSelf = existingPatients.FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
        if (existingSelf is not null)
        {
            return existingSelf;
        }

        PatientProfile selfProfile = PatientProfile.CreateUnconfirmedSelf(
            patientId: UuidV7.NewUuidV7(nowUtc),
            displayName: account.DisplayName,
            nowUtc: nowUtc,
            defaultSexAtBirth: SexAtBirth.Male,
            placeholderDateOfBirth: _unconfirmedSelfPlaceholderDob);

        return await _medicalVault.UpsertPatientProfileAsync(account.UserId, selfProfile, ct).ConfigureAwait(false);
    }

    private async Task SendAndPinGeneralistWelcomeAsync(
        long chatId,
        int generalistThreadId,
        PatientProfile selfProfile,
        ExactClinicalAge age,
        string locale,
        CancellationToken ct)
    {
        string welcomeMessage = BotLocalizedTextCatalog.OnboardingCompletedMessage(locale, selfProfile, age, generalistThreadId);
        int sentMsgId = await ActiveTransport.SendRichMessageAsync(
            chatId: chatId,
            messageThreadId: generalistThreadId,
            richMarkdown: welcomeMessage,
            inlineKeyboard: null,
            protectContent: true,
            ct: ct).ConfigureAwait(false);
        await ActiveTransport.PinChatMessageIfPossibleAsync(chatId, sentMsgId, ct).ConfigureAwait(false);
    }

    private async Task ProvisionSecondaryOnboardingSpecialistTopicsAsync(
        long chatId,
        Guid userId,
        PatientProfile selfProfile,
        string locale,
        DateTimeOffset nowUtc,
        List<(string Title, int ThreadId)> provisionedTopics,
        CancellationToken ct)
    {
        foreach (SpecialistPersonaDescriptor persona in SpecialistPersonaRegistry.DefaultSelfPersonas)
        {
            if (!persona.ProvisionOnOnboarding || persona.Purpose == TopicPurpose.Clinical)
            {
                continue;
            }

            if (persona.Purpose == TopicPurpose.PersonalTrainer)
            {
                string trainerTitle = persona.FormatTopicTitle(selfProfile);
                (int trainerThreadId, bool createdNew) = await EnsurePersonalTrainerTopicRouteAsync(
                    chatId,
                    userId,
                    selfProfile,
                    trainerTitle,
                    nowUtc,
                    ct).ConfigureAwait(false);

                if (createdNew)
                {
                    await SendAndPinTrainerWelcomeCardAsync(
                        chatId,
                        userId,
                        selfProfile,
                        trainerThreadId,
                        pinMessage: true,
                        locale,
                        ct).ConfigureAwait(false);
                }

                provisionedTopics.Add((trainerTitle, trainerThreadId));
            }
        }
    }

    private async Task HandleEnsureSpecialistTopicsCommandAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        (PatientProfile selfProfile, _) = await EnsureSelfPersonasAndLoadProfileAsync(
            update.ChatId,
            account,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);

        await SendTopicsWorkspaceHubAsync(update.ChatId, update.MessageThreadId, account.UserId, selfProfile, locale, ct)
            .ConfigureAwait(false);
    }

    private async Task<(PatientProfile SelfProfile, List<(string Title, int ThreadId)> Topics)> EnsureSelfPersonasAndLoadProfileAsync(
        long chatId,
        AccountRecord account,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        PatientProfile selfProfile = await EnsureOrCreateUnconfirmedSelfProfileAsync(account, nowUtc, ct)
            .ConfigureAwait(false);

        List<(string Title, int ThreadId)> selfTopics = [];
        int generalistThreadId = await EnsureDedicatedSelfGeneralistTopicAsync(
            chatId,
            account.UserId,
            selfProfile,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);
        selfTopics.Add((SpecialistPersonaRegistry.FormatSelfTopicTitle(TopicPurpose.Clinical, selfProfile), generalistThreadId));

        await ProvisionSecondaryOnboardingSpecialistTopicsAsync(
            chatId,
            account.UserId,
            selfProfile,
            locale,
            nowUtc,
            selfTopics,
            ct).ConfigureAwait(false);

        return (selfProfile, selfTopics);
    }

    private async Task<int> EnsureDedicatedSelfGeneralistTopicAsync(
        long chatId,
        Guid userId,
        PatientProfile selfProfile,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? existingClinical = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(userId, selfProfile.PatientId, TopicPurpose.Clinical, ct)
            .ConfigureAwait(false);

        if (existingClinical is { RouteStatus: TopicRouteStatus.Active, MessageThreadId: > 0 })
        {
            return existingClinical.MessageThreadId;
        }

        SpecialistPersonaDescriptor descriptor = SpecialistPersonaRegistry.GetByPurpose(TopicPurpose.Clinical);
        string generalistTitle = descriptor.FormatTopicTitle(selfProfile);
        int generalistThreadId = await ActiveTransport
            .CreateForumTopicAsync(chatId, generalistTitle, descriptor.TopicIconColor, ct)
            .ConfigureAwait(false);
        if (generalistThreadId <= 0)
        {
            throw new InvalidOperationException("CreateForumTopicAsync must return a positive MessageThreadId (> 0) for the General Physician Forum Topic.");
        }

        _ = await _controlPlane.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(
                RouteId: UuidV7.NewUuidV7(nowUtc),
                UserId: userId,
                TelegramChatId: chatId,
                MessageThreadId: generalistThreadId,
                PatientId: selfProfile.PatientId,
                Relationship: PatientRelationship.Self,
                TopicPurpose: TopicPurpose.Clinical,
                TimestampUtc: nowUtc),
            ct).ConfigureAwait(false);

        ExactClinicalAge age = selfProfile.GetCurrentAge(_timeProvider);
        await SendAndPinGeneralistWelcomeAsync(chatId, generalistThreadId, selfProfile, age, locale, ct)
            .ConfigureAwait(false);

        return generalistThreadId;
    }

    private async Task HandleUnmappedThreadFallbackAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (update.MessageThreadId == 0)
        {
            await HandleRootThreadClinicalFallbackAsync(update, senderUserId, account, locale, trimmedText, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        await HandleUnmappedTopicAsync(update, account, locale, nowUtc, ct).ConfigureAwait(false);
    }

    private async Task HandleRootThreadClinicalFallbackAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        (PatientProfile selfProfile, _) = await EnsureSelfPersonasAndLoadProfileAsync(
            update.ChatId,
            account,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);

        if (IsTrainerStartCommand(trimmedText))
        {
            await HandleTrainerStartCommandAsync(update, account, selfProfile, locale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        TopicPatientRouteRecord rootClinicalRoute = new(
            routeId: UuidV7.NewUuidV7(nowUtc),
            userId: account.UserId,
            telegramChatId: update.ChatId,
            messageThreadId: 0,
            patientId: selfProfile.PatientId,
            topicPurpose: TopicPurpose.Clinical,
            routeStatus: TopicRouteStatus.Active,
            createdAtUtc: nowUtc,
            updatedAtUtc: nowUtc);

        await DispatchRoutedTopicTurnAsync(
            update,
            senderUserId,
            account,
            rootClinicalRoute,
            locale,
            trimmedText,
            nowUtc,
            ct).ConfigureAwait(false);
    }

    private async Task HandleDependantCommandAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        string args = ExtractCommandArguments(trimmedText, "/dependant");
        if (args.StartsWith("add", StringComparison.OrdinalIgnoreCase))
        {
            string addArgs = args.Length == 3 ? string.Empty : args[3..].Trim();
            if (TryParseInlineDependantAddArgs(addArgs, nowUtc, out string? name, out DateOnly dob, out SexAtBirth sex))
            {
                _ = await ProvisionDependantAndForumTopicAsync(
                    update.ChatId,
                    update.MessageThreadId,
                    account,
                    name!,
                    dob,
                    sex,
                    locale,
                    nowUtc,
                    pendingQuarantineToken: null,
                    ct).ConfigureAwait(false);
                return;
            }
        }

        DependantWizardState wizard = _stateStore.StartDependantWizard(update.ChatId, update.MessageThreadId);
        await PromptNextDependantWizardStepAsync(update.ChatId, update.MessageThreadId, wizard, locale, ct).ConfigureAwait(false);
    }

    private async Task<bool> TryHandleActiveThreadWizardReplyAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(trimmedText) || trimmedText.StartsWith('/'))
        {
            return false;
        }

        DependantWizardState? depWizard = _stateStore.TryGetDependantWizard(update.ChatId, update.MessageThreadId);
        if (depWizard is not null)
        {
            await MedicalVaultSchemaMigrator
                .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
                .ConfigureAwait(false);
            await AdvanceDependantWizardFromTextAsync(update, account, depWizard, locale, trimmedText, nowUtc, ct).ConfigureAwait(false);
            return true;
        }

        PendingWorkoutMutationPrompt? workoutPrompt = _stateStore.TryGetPendingWorkoutMutation(update.ChatId, update.MessageThreadId);
        if (workoutPrompt is not null)
        {
            await MedicalVaultSchemaMigrator
                .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
                .ConfigureAwait(false);
            await ApplyPendingWorkoutMutationFromTextAsync(update, account, workoutPrompt, locale, trimmedText, nowUtc, ct).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private async Task AdvanceDependantWizardFromTextAsync(
        BotInboundUpdate update,
        AccountRecord account,
        DependantWizardState wizard,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(wizard.DisplayName))
        {
            if (trimmedText.Length > 120)
            {
                trimmedText = trimmedText[..120];
            }

            wizard.DisplayName = trimmedText;
            await PromptNextDependantWizardStepAsync(update.ChatId, update.MessageThreadId, wizard, locale, ct).ConfigureAwait(false);
            return;
        }

        if (!wizard.DateOfBirth.HasValue)
        {
            if (!TryParseValidBirthDate(trimmedText, nowUtc, out DateOnly dob))
            {
                _ = await _transport.SendTextMessageAsync(
                    update.ChatId,
                    update.MessageThreadId,
                    BotLocalizedTextCatalog.InvalidBirthDateMessage(locale),
                    forceReply: true,
                    ct: ct).ConfigureAwait(false);
                return;
            }

            wizard.DateOfBirth = dob;
            await PromptNextDependantWizardStepAsync(update.ChatId, update.MessageThreadId, wizard, locale, ct).ConfigureAwait(false);
            return;
        }

        if (TryParseSexAtBirthInput(trimmedText, out SexAtBirth sex))
        {
            wizard.SexAtBirth = sex;
            _stateStore.ClearDependantWizard(update.ChatId, update.MessageThreadId);
            _ = await ProvisionDependantAndForumTopicAsync(
                update.ChatId,
                update.MessageThreadId,
                account,
                wizard.DisplayName,
                wizard.DateOfBirth.Value,
                sex,
                locale,
                nowUtc,
                wizard.PendingQuarantineToken,
                ct).ConfigureAwait(false);
            return;
        }

        await PromptNextDependantWizardStepAsync(update.ChatId, update.MessageThreadId, wizard, locale, ct).ConfigureAwait(false);
    }

    private async Task HandleDependantWizardCallbackAsync(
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

        if (string.Equals(data, "dep:new", StringComparison.Ordinal))
        {
            DependantWizardState started = _stateStore.StartDependantWizard(update.ChatId, update.MessageThreadId);
            await PromptNextDependantWizardStepAsync(update.ChatId, update.MessageThreadId, started, locale, ct).ConfigureAwait(false);
            return;
        }

        if (data.StartsWith("dep:sex:", StringComparison.Ordinal))
        {
            DependantWizardState? wizard = _stateStore.TryGetDependantWizard(update.ChatId, update.MessageThreadId);
            if (wizard is null || string.IsNullOrWhiteSpace(wizard.DisplayName) || !wizard.DateOfBirth.HasValue)
            {
                return;
            }

            string sexToken = data["dep:sex:".Length..];
            if (!TryParseSexAtBirthInput(sexToken, out SexAtBirth sex))
            {
                return;
            }

            _stateStore.ClearDependantWizard(update.ChatId, update.MessageThreadId);
            _ = await ProvisionDependantAndForumTopicAsync(
                update.ChatId,
                update.MessageThreadId,
                account,
                wizard.DisplayName,
                wizard.DateOfBirth.Value,
                sex,
                locale,
                nowUtc,
                wizard.PendingQuarantineToken,
                ct).ConfigureAwait(false);
        }
    }

    private Task<int> PromptNextDependantWizardStepAsync(
        long chatId,
        int threadId,
        DependantWizardState wizard,
        string locale,
        CancellationToken ct)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        if (string.IsNullOrWhiteSpace(wizard.DisplayName))
        {
            string namePrompt = normalized switch
            {
                LanguageMirroringService.RussianLocale => "Добавление члена семьи — укажите имя пациента:",
                LanguageMirroringService.CzechLocale => "Přidání člena rodiny — zadejte jméno pacienta:",
                _ => "Add Family Member — please enter the patient's name:",
            };

            return _transport.SendTextMessageAsync(chatId, threadId, namePrompt, forceReply: true, ct: ct);
        }

        if (!wizard.DateOfBirth.HasValue)
        {
            string dobPrompt = normalized switch
            {
                LanguageMirroringService.RussianLocale => $"Введите дату рождения для {wizard.DisplayName} в формате YYYY-MM-DD:",
                LanguageMirroringService.CzechLocale => $"Zadejte datum narození pro {wizard.DisplayName} ve formátu YYYY-MM-DD:",
                _ => $"Enter Date of Birth for {wizard.DisplayName} in YYYY-MM-DD format:",
            };

            return _transport.SendTextMessageAsync(chatId, threadId, dobPrompt, forceReply: true, ct: ct);
        }

        (string femaleLabel, string maleLabel, string intersexLabel) = BotLocalizedTextCatalog.SexButtonLabels(normalized);
        IReadOnlyList<IReadOnlyList<BotInlineButton>> sexButtons =
        [
            [new BotInlineButton(femaleLabel, "dep:sex:f")],
            [new BotInlineButton(maleLabel, "dep:sex:m")],
            [new BotInlineButton(intersexLabel, "dep:sex:i")],
        ];

        return _transport.SendTextMessageAsync(
            chatId,
            threadId,
            BotLocalizedTextCatalog.DependantSexAtBirthPrompt(normalized, wizard.DateOfBirth.Value),
            inlineKeyboard: sexButtons,
            ct: ct);
    }

    private async Task<(PatientProfile Profile, TopicPatientRouteRecord Route)> ProvisionDependantAndForumTopicAsync(
        long chatId,
        int originThreadId,
        AccountRecord account,
        string displayName,
        DateOnly dateOfBirth,
        SexAtBirth sexAtBirth,
        string locale,
        DateTimeOffset nowUtc,
        string? pendingQuarantineToken,
        CancellationToken ct)
    {
        ExactClinicalAge age = ExactClinicalAge.FromBirthDate(dateOfBirth, nowUtc);
        PatientProfile persisted = await CreateAndPersistDependantProfileAsync(
            account.UserId,
            displayName,
            dateOfBirth,
            sexAtBirth,
            age.IsPediatric,
            nowUtc,
            ct).ConfigureAwait(false);

        string topicTitle = BotLocalizedTextCatalog.FormatDependantTopicTitle(persisted.DisplayName, age.IsPediatric);
        int createdThreadId = await _transport.CreateForumTopicAsync(chatId, topicTitle, ct).ConfigureAwait(false);
        if (createdThreadId <= 0)
        {
            throw new InvalidOperationException("CreateForumTopicAsync must return a positive MessageThreadId (> 0) for a dependant Forum Topic.");
        }

        TopicPatientRouteRecord route = await _controlPlane.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(
                RouteId: UuidV7.NewUuidV7(nowUtc),
                UserId: account.UserId,
                TelegramChatId: chatId,
                MessageThreadId: createdThreadId,
                PatientId: persisted.PatientId,
                Relationship: persisted.Relationship,
                TopicPurpose: TopicPurpose.Clinical,
                TimestampUtc: nowUtc),
            ct).ConfigureAwait(false);

        (int? trainerThreadId, string? trainerTitle) = age.IsPediatric
            ? ((int?)null, (string?)null)
            : await ProvisionAdultDependantTrainerTopicAsync(chatId, account.UserId, persisted, locale, nowUtc, ct).ConfigureAwait(false);

        await SendNewDependantTopicNotificationsAsync(
            chatId,
            originThreadId,
            createdThreadId,
            topicTitle,
            trainerThreadId,
            trainerTitle,
            persisted,
            age,
            locale,
            ct).ConfigureAwait(false);

        await MaybeCommitPendingQuarantineToNewDependantAsync(account, persisted, createdThreadId, pendingQuarantineToken, locale, nowUtc, ct)
            .ConfigureAwait(false);

        return (persisted, route);
    }

    private async Task<(int? ThreadId, string? Title)> ProvisionAdultDependantTrainerTopicAsync(
        long chatId,
        Guid userId,
        PatientProfile persisted,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string trainerTitle = BotLocalizedTextCatalog.FormatTrainerTopicTitle(persisted.DisplayName);
        (int createdTrainerThreadId, bool createdNewTrainer) = await EnsurePersonalTrainerTopicRouteAsync(
            chatId,
            userId,
            persisted,
            trainerTitle,
            nowUtc,
            ct).ConfigureAwait(false);

        if (createdNewTrainer)
        {
            await SendAndPinTrainerWelcomeCardAsync(
                chatId,
                userId,
                persisted,
                createdTrainerThreadId,
                pinMessage: true,
                locale,
                ct).ConfigureAwait(false);
        }

        return (createdTrainerThreadId, trainerTitle);
    }

    private Task<PatientProfile> CreateAndPersistDependantProfileAsync(
        Guid userId,
        string displayName,
        DateOnly dateOfBirth,
        SexAtBirth sexAtBirth,
        bool isPediatric,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        PatientRelationship relationship = isPediatric ? PatientRelationship.Child : PatientRelationship.Dependant;
        PatientProfile dependant = new(
            PatientId: UuidV7.NewUuidV7(nowUtc),
            Relationship: relationship,
            DisplayName: displayName.Trim(),
            LegalFullName: displayName.Trim(),
            VerifiedNameAliases: [],
            SexAtBirth: sexAtBirth,
            DateOfBirth: dateOfBirth,
            GestationalAgeAtBirthWeeks: null,
            KnownAllergies: [],
            ChronicConditions: [],
            IsArchived: false,
            CreatedAtUtc: nowUtc,
            UpdatedAtUtc: nowUtc,
            IsDemographicsConfirmed: true);

        return _medicalVault.UpsertPatientProfileAsync(userId, dependant, ct);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal notification helper sending welcome banner and origin pointer for newly created dependant topics.")]
    private async Task SendNewDependantTopicNotificationsAsync(
        long chatId,
        int originThreadId,
        int createdThreadId,
        string topicTitle,
        int? trainerThreadId,
        string? trainerTitle,
        PatientProfile persisted,
        ExactClinicalAge age,
        string locale,
        CancellationToken ct)
    {
        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(locale, persisted, age, TopicPurpose.Clinical);
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(locale, age.IsPediatric);
        int headerMsgId = await _transport.SendTextMessageAsync(
            chatId: chatId,
            messageThreadId: createdThreadId,
            text: $"{header}\n\n{disclaimer}",
            protectContent: true,
            ct: ct).ConfigureAwait(false);
        await _transport.PinChatMessageIfPossibleAsync(chatId, headerMsgId, ct).ConfigureAwait(false);

        if (originThreadId != createdThreadId)
        {
            string threadNum = createdThreadId.ToString(CultureInfo.InvariantCulture);
            string trainerNote = trainerThreadId is int trId && !string.IsNullOrWhiteSpace(trainerTitle)
                ? $" | \"{trainerTitle}\" (#{trId.ToString(CultureInfo.InvariantCulture)})"
                : string.Empty;
            string pointer = LanguageMirroringService.NormalizeLocale(locale) switch
            {
                LanguageMirroringService.RussianLocale => $"Создана отдельная клиническая тема \"{topicTitle}\" (#{threadNum}){trainerNote}.",
                LanguageMirroringService.CzechLocale => $"Vytvořeno samostatné klinické téma \"{topicTitle}\" (#{threadNum}){trainerNote}.",
                _ => $"Provisioned dedicated Clinical Topic \"{topicTitle}\" (#{threadNum}){trainerNote}.",
            };
            _ = await _transport.SendTextMessageAsync(chatId, originThreadId, pointer, ct: ct).ConfigureAwait(false);
        }
    }

    private async Task MaybeCommitPendingQuarantineToNewDependantAsync(
        AccountRecord account,
        PatientProfile persisted,
        int createdThreadId,
        string? pendingQuarantineToken,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pendingQuarantineToken))
        {
            return;
        }

        QuarantinedUploadContext? quarantined = _stateStore.TryGetQuarantinedUpload(pendingQuarantineToken, nowUtc);
        if (quarantined is null
            || quarantined.UserId != account.UserId
            || !quarantined.IdentityCheck.AllowedActions.Contains(DocumentResolutionAction.CreateNewDependantProfile))
        {
            return;
        }

        DateOnly? extractedDob = quarantined.ExtractedDocument.ExtractedHeaderDateOfBirth
            ?? quarantined.IdentityCheck.ExtractedHeaderDateOfBirth;
        if (extractedDob is DateOnly docDob && persisted.DateOfBirth != docDob)
        {
            return;
        }

        _ = _stateStore.RemoveQuarantinedUpload(pendingQuarantineToken);
        await RerouteAndCommitQuarantinedDocumentAsync(
            account,
            quarantined,
            persisted,
            createdThreadId,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);
    }

    private async Task HandlePatientsListCommandAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        IReadOnlyList<PatientProfile> patients = await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false);
        IReadOnlyList<TopicPatientRouteRecord> routes = await _controlPlane
            .ListTopicRoutesByUserAsync(account.UserId, ct)
            .ConfigureAwait(false);

        StringBuilder sb = new();
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        sb.AppendLine(normalized switch
        {
            LanguageMirroringService.RussianLocale => "Профили пациентов домохозяйства:",
            LanguageMirroringService.CzechLocale => "Profily pacientů v domácnosti:",
            _ => "Household Patient Profiles:",
        });

        foreach (PatientProfile p in patients)
        {
            TopicPatientRouteRecord? clinicalRoute = routes.FirstOrDefault(
                r => r.PatientId == p.PatientId && r.TopicPurpose == TopicPurpose.Clinical && r.RouteStatus == TopicRouteStatus.Active);
            TopicPatientRouteRecord? trainerRoute = routes.FirstOrDefault(
                r => r.PatientId == p.PatientId && r.TopicPurpose == TopicPurpose.PersonalTrainer && r.RouteStatus == TopicRouteStatus.Active);

            string clinicalRef = clinicalRoute is null ? "unbound" : $"#{clinicalRoute.MessageThreadId.ToString(CultureInfo.InvariantCulture)}";
            string trainerRef = trainerRoute is null ? "none" : $"#{trainerRoute.MessageThreadId.ToString(CultureInfo.InvariantCulture)}";
            if (!p.IsDemographicsConfirmed)
            {
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"- {p.DisplayName} ({p.Relationship}, demographics pending) — Clinical: {clinicalRef} | Trainer: {trainerRef}");
            }
            else
            {
                ExactClinicalAge age = p.GetAgeAt(DateOnly.FromDateTime(nowUtc.UtcDateTime));
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"- {p.DisplayName} ({p.Relationship}, {age.Years}y, {age.Mode}) — Clinical: {clinicalRef} | Trainer: {trainerRef}");
            }
        }

        string addLabel = normalized switch
        {
            LanguageMirroringService.RussianLocale => "Добавить члена семьи",
            LanguageMirroringService.CzechLocale => "Přidat člena rodiny",
            _ => "Add Family Member",
        };

        _ = await _transport.SendTextMessageAsync(
            update.ChatId,
            update.MessageThreadId,
            sb.ToString().TrimEnd(),
            inlineKeyboard: [[new BotInlineButton(addLabel, "dep:new")]],
            ct: ct).ConfigureAwait(false);
    }

    private async Task SendWhoAmICardAsync(
        long chatId,
        int threadId,
        AccountRecord account,
        PatientProfile patient,
        TopicPurpose purpose,
        string locale,
        CancellationToken ct)
    {
        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(locale, patient, age, purpose);
        string allergies = patient.KnownAllergies.Count == 0 ? "NKDA" : string.Join(", ", patient.KnownAllergies);
        string disclaimer = purpose == TopicPurpose.PersonalTrainer
            ? SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, confirmedPediatric)
            : SafetyDisclaimers.GetClinicalDisclaimer(locale, confirmedPediatric);

        string demographicsLines = patient.IsDemographicsConfirmed
            ? string.Create(CultureInfo.InvariantCulture, $"DOB: {patient.DateOfBirth:yyyy-MM-dd} ({age.Years}y)\nSex at Birth: {patient.SexAtBirth}\nMode: {age.Mode}")
            : "Demographics: Not yet confirmed (share in chat or upload a clinical report)";

        string body = string.Create(
            CultureInfo.InvariantCulture,
            $"{header}\n{demographicsLines}\nTopic Purpose: {purpose} (thread #{threadId})\nAllergies: {allergies}\nLanguage: {account.PreferredLanguageTag}\n\n{disclaimer}");

        _ = await _transport.SendTextMessageAsync(chatId, threadId, body, ct: ct).ConfigureAwait(false);
    }

    private async Task HandleUnmappedTopicAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.UnmappedTopicBlocked,
                Outcome: SecurityAuditOutcome.Denied,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: account.UserId,
                TelegramUserId: update.SenderUserId,
                TelegramChatId: update.ChatId,
                MessageThreadId: update.MessageThreadId),
            ct).ConfigureAwait(false);

        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);
        IReadOnlyList<PatientProfile> household = await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false);

        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string addLabel = normalized switch
        {
            LanguageMirroringService.RussianLocale => "Добавить члена семьи",
            LanguageMirroringService.CzechLocale => "Přidat člena rodiny",
            _ => "Add Family Member",
        };

        List<IReadOnlyList<BotInlineButton>> rows = [];
        foreach (PatientProfile candidate in household.Where(static p => p.Relationship != PatientRelationship.Self))
        {
            string bindToken = _stateStore.RegisterUnmappedTopicBindTarget(
                account.UserId,
                update.ChatId,
                update.MessageThreadId,
                candidate.PatientId,
                nowUtc);
            rows.Add([new BotInlineButton($"Bind to {candidate.DisplayName}", $"utop:{bindToken}")]);
        }

        rows.Add([new BotInlineButton(addLabel, "dep:new")]);

        _ = await _transport.SendTextMessageAsync(
            update.ChatId,
            update.MessageThreadId,
            BotLocalizedTextCatalog.UnmappedTopicBlockedMessage(locale),
            inlineKeyboard: rows,
            ct: ct).ConfigureAwait(false);
    }

    private async Task HandleUnmappedTopicBindCallbackAsync(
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

        string token8 = data["utop:".Length..];
        UnmappedTopicBindTarget? target = _stateStore.TryConsumeUnmappedTopicBindTarget(token8, nowUtc);
        if (target is null || target.UserId != account.UserId || target.ChatId != update.ChatId || target.MessageThreadId <= 0)
        {
            return;
        }

        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, target.PatientId, ct).ConfigureAwait(false);
        if (patient is null || patient.Relationship == PatientRelationship.Self)
        {
            return;
        }

        _ = await _controlPlane.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(
                RouteId: UuidV7.NewUuidV7(nowUtc),
                UserId: account.UserId,
                TelegramChatId: target.ChatId,
                MessageThreadId: target.MessageThreadId,
                PatientId: patient.PatientId,
                Relationship: patient.Relationship,
                TopicPurpose: TopicPurpose.Clinical,
                TimestampUtc: nowUtc),
            ct).ConfigureAwait(false);

        await SendWhoAmICardAsync(target.ChatId, target.MessageThreadId, account, patient, TopicPurpose.Clinical, locale, ct)
            .ConfigureAwait(false);
    }

    internal static bool TryParseInlineDependantAddArgs(
        string rawArgs,
        DateTimeOffset nowUtc,
        out string? displayName,
        out DateOnly dateOfBirth,
        out SexAtBirth sexAtBirth)
    {
        displayName = null;
        dateOfBirth = default;
        sexAtBirth = default;

        if (string.IsNullOrWhiteSpace(rawArgs))
        {
            return false;
        }

        string[] parts = rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 3)
        {
            return false;
        }

        string sexToken = parts[^1];
        string dobToken = parts[^2];
        string namePart = string.Join(' ', parts[..^2]).Trim().Trim('"', '\'', '«', '»', '„', '“');

        if (string.IsNullOrWhiteSpace(namePart)
            || !TryParseValidBirthDate(dobToken, nowUtc, out dateOfBirth)
            || !TryParseSexAtBirthInput(sexToken, out sexAtBirth))
        {
            return false;
        }

        displayName = namePart;
        return true;
    }

    internal static bool TryParseValidBirthDate(string rawText, DateTimeOffset nowUtc, out DateOnly birthDate)
    {
        birthDate = default;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        if (!DateOnly.TryParseExact(rawText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly candidate))
        {
            return false;
        }

        DateOnly todayUtc = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        DateOnly earliestAllowed = todayUtc.AddYears(-125);
        if (candidate > todayUtc || candidate < earliestAllowed)
        {
            return false;
        }

        birthDate = candidate;
        return true;
    }

    internal static bool TryParseSexAtBirthInput(string rawText, out SexAtBirth sexAtBirth)
    {
        sexAtBirth = default;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        string normalized = rawText.Trim().ToUpperInvariant();
        switch (normalized)
        {
            case "F" or "FEMALE" or "Ж" or "ЖЕН" or "ЖЕНСКИЙ" or "Ž" or "Z" or "ŽENA" or "ZENA":
                sexAtBirth = SexAtBirth.Female;
                return true;
            case "M" or "MALE" or "М" or "МУЖ" or "МУЖСКОЙ" or "MUŽ" or "MUZ":
                sexAtBirth = SexAtBirth.Male;
                return true;
            case "I" or "INTERSEX" or "И" or "ИНТЕРСЕКС":
                sexAtBirth = SexAtBirth.Intersex;
                return true;
            default:
                return false;
        }
    }
}
