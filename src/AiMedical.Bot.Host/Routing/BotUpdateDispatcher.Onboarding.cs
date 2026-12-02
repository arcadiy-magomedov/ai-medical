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
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        string initialLocale = LanguageMirroringService.NormalizeLocale(
            update.SenderLanguageCode ?? account.PreferredLanguageTag);
        OnboardingWizardState wizard = _stateStore.GetOrCreateOnboarding(account.UserId, update.ChatId, initialLocale);
        wizard.PreferredLocale = initialLocale;

        await SendOnboardingDobPromptAsync(update.ChatId, account.DisplayName, wizard.PreferredLocale, ct).ConfigureAwait(false);
    }

    private async Task HandlePendingOnboardingTurnAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        OnboardingWizardState wizard = _stateStore.GetOrCreateOnboarding(account.UserId, update.ChatId, detectedLocale);

        if (!string.IsNullOrWhiteSpace(update.CallbackData))
        {
            await HandleOnboardingCallbackAsync(update, account, wizard, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        string trimmedText = update.Text?.Trim() ?? string.Empty;
        if (update.DocumentAttachment is not null || string.IsNullOrWhiteSpace(trimmedText))
        {
            await PromptCurrentOnboardingStepAsync(update.ChatId, account, wizard, ct).ConfigureAwait(false);
            return;
        }

        if (StartsWithCommand(trimmedText, "/start"))
        {
            await HandleRepeatedStartDuringOnboardingAsync(update, account, wizard, trimmedText, ct).ConfigureAwait(false);
            return;
        }

        if (!trimmedText.StartsWith('/'))
        {
            wizard.PreferredLocale = _languageMirroring.DetectUserTurnLocale(trimmedText, wizard.PreferredLocale);
        }

        await AdvanceOnboardingStepFromTextAsync(update.ChatId, account, wizard, trimmedText, nowUtc, ct).ConfigureAwait(false);
    }

    private async Task HandleRepeatedStartDuringOnboardingAsync(
        BotInboundUpdate update,
        AccountRecord account,
        OnboardingWizardState wizard,
        string trimmedText,
        CancellationToken ct)
    {
        if (update.MessageId is int msgId && TryExtractStartToken(trimmedText, out _))
        {
            await _transport.DeleteMessageIfPossibleAsync(update.ChatId, msgId, ct).ConfigureAwait(false);
        }

        _ = await PromptCurrentOnboardingStepAsync(update.ChatId, account, wizard, ct).ConfigureAwait(false);
    }

    private async Task AdvanceOnboardingStepFromTextAsync(
        long chatId,
        AccountRecord account,
        OnboardingWizardState wizard,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!wizard.DateOfBirth.HasValue)
        {
            if (!TryParseValidBirthDate(trimmedText, nowUtc, out DateOnly parsedDob))
            {
                _ = await _transport.SendTextMessageAsync(
                    chatId,
                    messageThreadId: 0,
                    text: BotLocalizedTextCatalog.OnboardingInvalidDob(wizard.PreferredLocale),
                    forceReply: true,
                    ct: ct).ConfigureAwait(false);
                return;
            }

            wizard.DateOfBirth = parsedDob;
            _ = await SendOnboardingSexPromptAsync(chatId, wizard.PreferredLocale, parsedDob, ct).ConfigureAwait(false);
            return;
        }

        if (TryParseSexAtBirthInput(trimmedText, out SexAtBirth parsedSex))
        {
            wizard.SexAtBirth = parsedSex;
            await CompleteOnboardingAndActivateAccountAsync(chatId, account, wizard, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        _ = await SendOnboardingSexPromptAsync(chatId, wizard.PreferredLocale, wizard.DateOfBirth.Value, ct).ConfigureAwait(false);
    }

    private async Task HandleOnboardingCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        OnboardingWizardState wizard,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string data = update.CallbackData!;
        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        if (data.StartsWith("onb:lang:", StringComparison.Ordinal))
        {
            string selectedLang = LanguageMirroringService.NormalizeLocale(data["onb:lang:".Length..]);
            wizard.PreferredLocale = selectedLang;
            await PromptCurrentOnboardingStepAsync(update.ChatId, account, wizard, ct).ConfigureAwait(false);
            return;
        }

        if (data.StartsWith("onb:sex:", StringComparison.Ordinal) && wizard.DateOfBirth.HasValue)
        {
            string sexCode = data["onb:sex:".Length..];
            if (TryParseSexAtBirthInput(sexCode, out SexAtBirth parsedSex))
            {
                wizard.SexAtBirth = parsedSex;
                await CompleteOnboardingAndActivateAccountAsync(update.ChatId, account, wizard, nowUtc, ct).ConfigureAwait(false);
            }
        }
    }

    private Task<int> PromptCurrentOnboardingStepAsync(
        long chatId,
        AccountRecord account,
        OnboardingWizardState wizard,
        CancellationToken ct) =>
        wizard.DateOfBirth.HasValue
            ? SendOnboardingSexPromptAsync(chatId, wizard.PreferredLocale, wizard.DateOfBirth.Value, ct)
            : SendOnboardingDobPromptAsync(chatId, account.DisplayName, wizard.PreferredLocale, ct);

    private Task<int> SendOnboardingDobPromptAsync(
        long chatId,
        string displayName,
        string locale,
        CancellationToken ct)
    {
        IReadOnlyList<IReadOnlyList<BotInlineButton>> languageKeyboard =
        [
            [
                new BotInlineButton("🇬🇧 English", "onb:lang:en"),
                new BotInlineButton("🇷🇺 Русский", "onb:lang:ru"),
                new BotInlineButton("🇨🇿 Čeština", "onb:lang:cs"),
            ],
        ];

        return _transport.SendTextMessageAsync(
            chatId: chatId,
            messageThreadId: 0,
            text: BotLocalizedTextCatalog.OnboardingPromptDob(locale, displayName),
            inlineKeyboard: languageKeyboard,
            forceReply: false,
            protectContent: true,
            ct: ct);
    }

    private Task<int> SendOnboardingSexPromptAsync(
        long chatId,
        string locale,
        DateOnly dob,
        CancellationToken ct)
    {
        (string femaleLabel, string maleLabel, string intersexLabel) = BotLocalizedTextCatalog.SexButtonLabels(locale);
        IReadOnlyList<IReadOnlyList<BotInlineButton>> sexKeyboard =
        [
            [new BotInlineButton(femaleLabel, "onb:sex:f")],
            [new BotInlineButton(maleLabel, "onb:sex:m")],
            [new BotInlineButton(intersexLabel, "onb:sex:i")],
        ];

        return _transport.SendTextMessageAsync(
            chatId: chatId,
            messageThreadId: 0,
            text: BotLocalizedTextCatalog.OnboardingPromptSexAtBirth(locale, dob),
            inlineKeyboard: sexKeyboard,
            forceReply: false,
            protectContent: true,
            ct: ct);
    }

    private async Task CompleteOnboardingAndActivateAccountAsync(
        long chatId,
        AccountRecord account,
        OnboardingWizardState wizard,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        DateOnly dob = wizard.DateOfBirth ?? throw new InvalidOperationException("Onboarding requires DateOfBirth before completion.");
        SexAtBirth sex = wizard.SexAtBirth ?? throw new InvalidOperationException("Onboarding requires SexAtBirth before completion.");
        string normalizedLocale = LanguageMirroringService.NormalizeLocale(wizard.PreferredLocale);

        PatientProfile persistedSelf = await CreateAndPersistSelfProfileAsync(account, dob, sex, nowUtc, ct).ConfigureAwait(false);

        string generalistTitle = SpecialistPersonaRegistry.FormatSelfTopicTitle(TopicPurpose.Clinical, persistedSelf);
        int generalistThreadId = await _transport.CreateForumTopicAsync(chatId, generalistTitle, ct).ConfigureAwait(false);
        if (generalistThreadId <= 0)
        {
            throw new InvalidOperationException("CreateForumTopicAsync must return a positive MessageThreadId (> 0) for the Generalist Forum Topic.");
        }

        _ = await _controlPlane.ActivateAccountOnboardingAsync(
            new ActivateAccountOnboardingRequest(
                UserId: account.UserId,
                SelfPatientId: persistedSelf.PatientId,
                GeneralRouteId: UuidV7.NewUuidV7(nowUtc),
                TelegramChatId: chatId,
                PreferredLanguageTag: normalizedLocale,
                ActivatedAtUtc: nowUtc,
                ClinicalMessageThreadId: generalistThreadId),
            ct).ConfigureAwait(false);

        _stateStore.ClearOnboarding(account.UserId, chatId);

        ExactClinicalAge age = persistedSelf.GetCurrentAge(_timeProvider);
        await SendAndPinGeneralistWelcomeAsync(chatId, generalistThreadId, persistedSelf, age, normalizedLocale, ct)
            .ConfigureAwait(false);

        List<(string Title, int ThreadId)> provisionedTopics = [(generalistTitle, generalistThreadId)];
        await ProvisionSecondaryOnboardingSpecialistTopicsAsync(
            chatId, account.UserId, persistedSelf, normalizedLocale, nowUtc, provisionedTopics, ct)
            .ConfigureAwait(false);

        _ = await _transport.SendTextMessageAsync(
            chatId: chatId,
            messageThreadId: 0,
            text: BotLocalizedTextCatalog.SpecialistTopicsReadyMessage(normalizedLocale, provisionedTopics),
            protectContent: true,
            ct: ct).ConfigureAwait(false);
    }

    private Task<PatientProfile> CreateAndPersistSelfProfileAsync(
        AccountRecord account,
        DateOnly dateOfBirth,
        SexAtBirth sexAtBirth,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        PatientProfile selfProfile = new(
            PatientId: UuidV7.NewUuidV7(nowUtc),
            Relationship: PatientRelationship.Self,
            DisplayName: account.DisplayName,
            LegalFullName: account.DisplayName,
            VerifiedNameAliases: [],
            SexAtBirth: sexAtBirth,
            DateOfBirth: dateOfBirth,
            GestationalAgeAtBirthWeeks: null,
            KnownAllergies: [],
            ChronicConditions: [],
            IsArchived: false,
            CreatedAtUtc: nowUtc,
            UpdatedAtUtc: nowUtc);

        return _medicalVault.UpsertPatientProfileAsync(account.UserId, selfProfile, ct);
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
        int sentMsgId = await _transport.SendTextMessageAsync(
            chatId: chatId,
            messageThreadId: generalistThreadId,
            text: welcomeMessage,
            protectContent: true,
            ct: ct).ConfigureAwait(false);
        await _transport.PinChatMessageIfPossibleAsync(chatId, sentMsgId, ct).ConfigureAwait(false);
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
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        IReadOnlyList<PatientProfile> patients = await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false);
        PatientProfile? selfProfile = patients.FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
        if (selfProfile is null)
        {
            await HandleUnmappedTopicAsync(update, account, locale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        List<(string Title, int ThreadId)> selfTopics = [];
        int generalistThreadId = await EnsureDedicatedSelfGeneralistTopicAsync(
            update.ChatId,
            account.UserId,
            selfProfile,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);
        selfTopics.Add((SpecialistPersonaRegistry.FormatSelfTopicTitle(TopicPurpose.Clinical, selfProfile), generalistThreadId));

        await ProvisionSecondaryOnboardingSpecialistTopicsAsync(
            update.ChatId,
            account.UserId,
            selfProfile,
            locale,
            nowUtc,
            selfTopics,
            ct).ConfigureAwait(false);

        _ = await _transport.SendTextMessageAsync(
            chatId: update.ChatId,
            messageThreadId: update.MessageThreadId,
            text: BotLocalizedTextCatalog.SpecialistTopicsReadyMessage(locale, selfTopics),
            protectContent: true,
            ct: ct).ConfigureAwait(false);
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

        string generalistTitle = SpecialistPersonaRegistry.FormatSelfTopicTitle(TopicPurpose.Clinical, selfProfile);
        int generalistThreadId = await _transport.CreateForumTopicAsync(chatId, generalistTitle, ct).ConfigureAwait(false);
        if (generalistThreadId <= 0)
        {
            throw new InvalidOperationException("CreateForumTopicAsync must return a positive MessageThreadId (> 0) for the Generalist Forum Topic.");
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
        AccountRecord account,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (update.MessageThreadId == 0 && IsTrainerStartCommand(trimmedText))
        {
            await MedicalVaultSchemaMigrator
                .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
                .ConfigureAwait(false);

            IReadOnlyList<PatientProfile> patients = await _medicalVault
                .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
                .ConfigureAwait(false);
            PatientProfile? selfProfile = patients.FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
            if (selfProfile is not null)
            {
                await HandleTrainerStartCommandAsync(update, account, selfProfile, locale, nowUtc, ct).ConfigureAwait(false);
                return;
            }
        }

        if (update.MessageThreadId == 0)
        {
            await HandleUnmappedRootThreadAsync(update, account, locale, nowUtc, ct).ConfigureAwait(false);
            return;
        }

        await HandleUnmappedTopicAsync(update, account, locale, nowUtc, ct).ConfigureAwait(false);
    }

    private async Task HandleUnmappedRootThreadAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        _ = await _controlPlane.AppendSecurityAuditEventAsync(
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

        List<(string Title, int ThreadId)> activeTopics = await BuildActiveTopicDirectoryAsync(account.UserId, nowUtc, ct)
            .ConfigureAwait(false);

        _ = await _transport.SendTextMessageAsync(
            update.ChatId,
            messageThreadId: 0,
            text: BotLocalizedTextCatalog.RootThreadSpecialistHubMessage(locale, activeTopics),
            protectContent: true,
            ct: ct).ConfigureAwait(false);
    }

    private async Task<List<(string Title, int ThreadId)>> BuildActiveTopicDirectoryAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(userId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        IReadOnlyList<PatientProfile> patients = await _medicalVault
            .ListHouseholdPatientsAsync(userId, includeArchived: false, ct)
            .ConfigureAwait(false);
        IReadOnlyList<TopicPatientRouteRecord> routes = await _controlPlane
            .ListTopicRoutesByUserAsync(userId, ct)
            .ConfigureAwait(false);

        Dictionary<Guid, PatientProfile> patientById = patients.ToDictionary(static p => p.PatientId);
        List<(string Title, int ThreadId)> entries = [];

        foreach (TopicPatientRouteRecord route in routes)
        {
            if (route.RouteStatus != TopicRouteStatus.Active || !patientById.TryGetValue(route.PatientId, out PatientProfile? patient))
            {
                continue;
            }

            string title = FormatRouteDirectoryTitle(patient, route.TopicPurpose, nowUtc);
            entries.Add((title, route.MessageThreadId));
        }

        return entries;
    }

    private static string FormatRouteDirectoryTitle(
        PatientProfile patient,
        TopicPurpose purpose,
        DateTimeOffset nowUtc)
    {
        if (purpose == TopicPurpose.PersonalTrainer)
        {
            return BotLocalizedTextCatalog.FormatTrainerTopicTitle(patient.DisplayName);
        }

        if (patient.Relationship == PatientRelationship.Self)
        {
            return SpecialistPersonaRegistry.FormatSelfTopicTitle(purpose, patient);
        }

        ExactClinicalAge age = ExactClinicalAge.FromBirthDate(patient.DateOfBirth, nowUtc);
        return BotLocalizedTextCatalog.FormatDependantTopicTitle(patient.DisplayName, age.IsPediatric);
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
            await AdvanceDependantWizardFromTextAsync(update, account, depWizard, locale, trimmedText, nowUtc, ct).ConfigureAwait(false);
            return true;
        }

        TrainerGoalWizardState? goalWizard = _stateStore.TryGetTrainerGoalWizard(update.ChatId, update.MessageThreadId);
        if (goalWizard is not null && goalWizard.EquipmentConfirmed)
        {
            await CompleteTrainerGoalWizardWithSummaryAsync(update, account, goalWizard, locale, trimmedText, nowUtc, ct).ConfigureAwait(false);
            return true;
        }

        PendingWorkoutMutationPrompt? workoutPrompt = _stateStore.TryGetPendingWorkoutMutation(update.ChatId, update.MessageThreadId);
        if (workoutPrompt is not null)
        {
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
                    BotLocalizedTextCatalog.OnboardingInvalidDob(locale),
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
                LanguageMirroringService.RussianLocale => "➕ Создание профиля иждивенца — введите имя пациента:",
                LanguageMirroringService.CzechLocale => "➕ Přidání člena domácnosti — zadejte jméno pacienta:",
                _ => "➕ Add Dependant — please enter the patient's name:",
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
            BotLocalizedTextCatalog.OnboardingPromptSexAtBirth(normalized, wizard.DateOfBirth.Value),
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

        await SendNewDependantTopicNotificationsAsync(chatId, originThreadId, createdThreadId, topicTitle, persisted, age, locale, ct)
            .ConfigureAwait(false);

        await MaybeCommitPendingQuarantineToNewDependantAsync(account, persisted, createdThreadId, pendingQuarantineToken, locale, nowUtc, ct)
            .ConfigureAwait(false);

        return (persisted, route);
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
            UpdatedAtUtc: nowUtc);

        return _medicalVault.UpsertPatientProfileAsync(userId, dependant, ct);
    }

    private async Task SendNewDependantTopicNotificationsAsync(
        long chatId,
        int originThreadId,
        int createdThreadId,
        string topicTitle,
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
            string pointer = LanguageMirroringService.NormalizeLocale(locale) switch
            {
                LanguageMirroringService.RussianLocale => $"✅ Создана отдельная клиническая тема «{topicTitle}» (#{threadNum}).",
                LanguageMirroringService.CzechLocale => $"✅ Vytvořeno samostatné klinické téma „{topicTitle}“ (#{threadNum}).",
                _ => $"✅ Provisioned dedicated Clinical Topic \"{topicTitle}\" (#{threadNum}).",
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
            LanguageMirroringService.RussianLocale => "🏠 Профили пациентов домохозяйства:",
            LanguageMirroringService.CzechLocale => "🏠 Profily pacientů v domácnosti:",
            _ => "🏠 Household Patient Profiles:",
        });

        foreach (PatientProfile p in patients)
        {
            ExactClinicalAge age = ExactClinicalAge.FromBirthDate(p.DateOfBirth, nowUtc);
            TopicPatientRouteRecord? clinicalRoute = routes.FirstOrDefault(
                r => r.PatientId == p.PatientId && r.TopicPurpose == TopicPurpose.Clinical && r.RouteStatus == TopicRouteStatus.Active);
            TopicPatientRouteRecord? trainerRoute = routes.FirstOrDefault(
                r => r.PatientId == p.PatientId && r.TopicPurpose == TopicPurpose.PersonalTrainer && r.RouteStatus == TopicRouteStatus.Active);

            string clinicalRef = clinicalRoute is null ? "unbound" : $"#{clinicalRoute.MessageThreadId.ToString(CultureInfo.InvariantCulture)}";
            string trainerRef = trainerRoute is null ? "—" : $"#{trainerRoute.MessageThreadId.ToString(CultureInfo.InvariantCulture)}";
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"• {p.DisplayName} ({p.Relationship} · {age.Years}y · {age.Mode}) — Clinical: {clinicalRef} | Trainer: {trainerRef}");
        }

        string addLabel = normalized switch
        {
            LanguageMirroringService.RussianLocale => "➕ Добавить иждивенца",
            LanguageMirroringService.CzechLocale => "➕ Přidat člena domácnosti",
            _ => "➕ Add Dependant",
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
        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(locale, patient, age, purpose);
        string allergies = patient.KnownAllergies.Count == 0 ? "NKDA" : string.Join(", ", patient.KnownAllergies);
        string disclaimer = purpose == TopicPurpose.PersonalTrainer
            ? SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, age.IsPediatric)
            : SafetyDisclaimers.GetClinicalDisclaimer(locale, age.IsPediatric);

        string body = string.Create(
            CultureInfo.InvariantCulture,
            $"{header}\nDOB: {patient.DateOfBirth:yyyy-MM-dd} ({age.Years}y)\nSex at Birth: {patient.SexAtBirth}\nMode: {age.Mode}\nTopic Purpose: {purpose} (thread #{threadId})\nAllergies: {allergies}\nLanguage: {account.PreferredLanguageTag}\n\n{disclaimer}");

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

        List<IReadOnlyList<BotInlineButton>> rows = [];
        foreach (PatientProfile candidate in household.Where(static p => p.Relationship != PatientRelationship.Self))
        {
            string bindToken = _stateStore.RegisterUnmappedTopicBindTarget(
                account.UserId,
                update.ChatId,
                update.MessageThreadId,
                candidate.PatientId,
                nowUtc);
            rows.Add([new BotInlineButton($"🔗 {candidate.DisplayName}", $"utop:{bindToken}")]);
        }

        rows.Add([new BotInlineButton("➕ Register New Dependant", "dep:new")]);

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
