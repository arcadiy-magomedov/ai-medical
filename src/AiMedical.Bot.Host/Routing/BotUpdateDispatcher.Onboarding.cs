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
            _ = await ActivateSingleChatAccountAsync(
                update.ChatId,
                account,
                initialLocale,
                sendWelcomeMessage: true,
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

        bool isStartOnly = update.DocumentAttachment is null
            && (string.IsNullOrWhiteSpace(trimmedText) || StartsWithCommand(trimmedText, "/start"));
        bool shouldContinueDispatch = !isLegacyOnboardingCallback
            && (update.DocumentAttachment is not null
                || !string.IsNullOrWhiteSpace(update.CallbackData)
                || !isStartOnly);

        AccountRecord activated = await ActivateSingleChatAccountAsync(
            update.ChatId,
            account,
            detectedLocale,
            sendWelcomeMessage: !shouldContinueDispatch,
            nowUtc,
            ct).ConfigureAwait(false);

        return (activated, shouldContinueDispatch);
    }

    private async Task<AccountRecord> ActivateSingleChatAccountAsync(
        long chatId,
        AccountRecord account,
        string locale,
        bool sendWelcomeMessage,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string normalizedLocale = LanguageMirroringService.NormalizeLocale(locale);
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        PatientProfile persistedSelf = await EnsureOrCreateUnconfirmedSelfProfileAsync(account, nowUtc, ct)
            .ConfigureAwait(false);

        (AccountRecord activatedAccount, _) = await _controlPlane.ActivateAccountOnboardingAsync(
            new ActivateAccountOnboardingRequest(
                UserId: account.UserId,
                SelfPatientId: persistedSelf.PatientId,
                GeneralRouteId: UuidV7.NewUuidV7(nowUtc),
                TelegramChatId: chatId,
                PreferredLanguageTag: normalizedLocale,
                ActivatedAtUtc: nowUtc,
                ClinicalMessageThreadId: 0),
            ct).ConfigureAwait(false);

        await ActiveTransport.DeleteMyCommandsAsync(languageCode: null, ct).ConfigureAwait(false);

        if (sendWelcomeMessage)
        {
            ExactClinicalAge age = persistedSelf.GetCurrentAge(_timeProvider);
            string welcome = BotLocalizedTextCatalog.OnboardingCompletedMessage(normalizedLocale, persistedSelf, age);
            _ = await ActiveTransport.SendTextMessageAsync(
                chatId: chatId,
                messageThreadId: 0,
                text: welcome,
                protectContent: true,
                ct: ct).ConfigureAwait(false);
        }

        return activatedAccount;
    }

    private async Task<(PatientProfile Patient, TopicPatientRouteRecord Route)> ResolveActiveSingleChatPatientAsync(
        BotInboundUpdate update,
        AccountRecord account,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        PatientProfile? patient = null;
        if (_stateStore.TryGetSelectedPatient(account.UserId, update.ChatId) is Guid selectedId)
        {
            PatientProfile? candidate = await _medicalVault.GetPatientByIdAsync(account.UserId, selectedId, ct).ConfigureAwait(false);
            if (candidate is { IsArchived: false })
            {
                patient = candidate;
            }
        }

        TopicPatientRouteRecord? existingRoute = await _controlPlane
            .ResolveActiveTopicRouteAsync(update.ChatId, update.MessageThreadId, ct)
            .ConfigureAwait(false);

        if (patient is null && existingRoute is not null && existingRoute.UserId == account.UserId)
        {
            PatientProfile? routedPatient = await _medicalVault.GetPatientByIdAsync(account.UserId, existingRoute.PatientId, ct).ConfigureAwait(false);
            if (routedPatient is { IsArchived: false })
            {
                patient = routedPatient;
            }
        }

        patient ??= await EnsureOrCreateUnconfirmedSelfProfileAsync(account, nowUtc, ct).ConfigureAwait(false);

        TopicPatientRouteRecord effectiveRoute = new(
            routeId: existingRoute?.RouteId ?? UuidV7.NewUuidV7(nowUtc),
            userId: account.UserId,
            telegramChatId: update.ChatId,
            messageThreadId: update.MessageThreadId,
            patientId: patient.PatientId,
            topicPurpose: TopicPurpose.Clinical,
            routeStatus: TopicRouteStatus.Active,
            createdAtUtc: existingRoute?.CreatedAtUtc ?? nowUtc,
            updatedAtUtc: nowUtc);

        return (patient, effectiveRoute);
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

    private Task<int> HandleHelpCommandAsync(BotInboundUpdate update, string locale, CancellationToken ct)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string text = normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                "Отправьте медицинский PDF, фото анализов или клинический вопрос в свободной форме — нужная специализация подключается автоматически.\n\n" +
                "- /patients — переключить профиль члена семьи или добавить нового\n" +
                "- /whoami — показать активный профиль\n" +
                "- /cancel — отменить активный запрос",
            LanguageMirroringService.CzechLocale =>
                "Nahrajte lékařské PDF, fotografii výsledků nebo položte jakýkoli zdravotní dotaz — potřebná specializace se zvolí automaticky.\n\n" +
                "- /patients — přepnout nebo přidat člena rodiny\n" +
                "- /whoami — zobrazit aktivní profil\n" +
                "- /cancel — zrušit aktivní požadavek",
            _ =>
                "Upload a lab PDF, specialist report, clinical photo, or ask any health question directly — the appropriate specialty is routed automatically.\n\n" +
                "- /patients — switch active family profile or add a family member\n" +
                "- /whoami — show the active profile\n" +
                "- /cancel — cancel an active prompt",
        };
        return ActiveTransport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, text, protectContent: true, ct: ct);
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
                _ = await ProvisionDependantProfileAsync(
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
            _ = await ProvisionDependantProfileAsync(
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
            _ = await ProvisionDependantProfileAsync(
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

    private async Task<PatientProfile> ProvisionDependantProfileAsync(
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

        _stateStore.SetSelectedPatient(account.UserId, chatId, persisted.PatientId);

        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(locale, persisted, age, TopicPurpose.Clinical);
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(locale, age.IsPediatric);
        string confirmation = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => $"Добавлен профиль члена семьи и выбран активным в этом чате: {header}.\n\n{disclaimer}",
            LanguageMirroringService.CzechLocale => $"Přidán profil člena rodiny a nastaven jako aktivní v tomto chatu: {header}.\n\n{disclaimer}",
            _ => $"Added family member profile and switched active chat context to: {header}.\n\n{disclaimer}",
        };
        _ = await _transport.SendTextMessageAsync(
            chatId: chatId,
            messageThreadId: originThreadId,
            text: confirmation,
            protectContent: true,
            ct: ct).ConfigureAwait(false);

        await MaybeCommitPendingQuarantineToNewDependantAsync(account, persisted, originThreadId, pendingQuarantineToken, locale, nowUtc, ct)
            .ConfigureAwait(false);

        return persisted;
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

    private async Task MaybeCommitPendingQuarantineToNewDependantAsync(
        AccountRecord account,
        PatientProfile persisted,
        int targetThreadId,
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
            targetThreadId,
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
        Guid? activeId = _stateStore.TryGetSelectedPatient(account.UserId, update.ChatId)
            ?? patients.FirstOrDefault(static p => p.Relationship == PatientRelationship.Self)?.PatientId;

        StringBuilder sb = new();
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        sb.AppendLine(normalized switch
        {
            LanguageMirroringService.RussianLocale => "Профили пациентов домохозяйства:",
            LanguageMirroringService.CzechLocale => "Profily pacientů v domácnosti:",
            _ => "Household Patient Profiles:",
        });

        List<IReadOnlyList<BotInlineButton>> buttons = [];
        foreach (PatientProfile p in patients)
        {
            string activeMark = activeId == p.PatientId ? " [active]" : string.Empty;
            if (!p.IsDemographicsConfirmed)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {p.DisplayName} ({p.Relationship}, demographics pending){activeMark}");
            }
            else
            {
                ExactClinicalAge age = p.GetAgeAt(DateOnly.FromDateTime(nowUtc.UtcDateTime));
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {p.DisplayName} ({p.Relationship}, {age.Years}y, {age.Mode}){activeMark}");
            }

            if (activeId != p.PatientId)
            {
                string switchLabel = normalized switch
                {
                    LanguageMirroringService.RussianLocale => $"Переключить на {p.DisplayName}",
                    LanguageMirroringService.CzechLocale => $"Přepnout na {p.DisplayName}",
                    _ => $"Switch to {p.DisplayName}",
                };
                buttons.Add([new BotInlineButton(switchLabel, $"pat:sel:{UuidV7.FormatCanonical(p.PatientId)}")]);
            }
        }

        string addLabel = normalized switch
        {
            LanguageMirroringService.RussianLocale => "Добавить члена семьи",
            LanguageMirroringService.CzechLocale => "Přidat člena rodiny",
            _ => "Add Family Member",
        };
        buttons.Add([new BotInlineButton(addLabel, "dep:new")]);

        _ = await _transport.SendTextMessageAsync(
            update.ChatId,
            update.MessageThreadId,
            sb.ToString().TrimEnd(),
            inlineKeyboard: buttons,
            ct: ct).ConfigureAwait(false);
    }

    private async Task HandleSelectPatientCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        string data,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        string rawId = data["pat:sel:".Length..];
        if (!Guid.TryParseExact(rawId, "D", out Guid targetPatientId))
        {
            return;
        }

        PatientProfile? target = await _medicalVault.GetPatientByIdAsync(account.UserId, targetPatientId, ct).ConfigureAwait(false);
        if (target is null || target.IsArchived)
        {
            return;
        }

        _stateStore.SetSelectedPatient(account.UserId, update.ChatId, target.PatientId);
        await SendWhoAmICardAsync(update.ChatId, update.MessageThreadId, account, target, locale, ct).ConfigureAwait(false);
    }

    private async Task SendWhoAmICardAsync(
        long chatId,
        int threadId,
        AccountRecord account,
        PatientProfile patient,
        string locale,
        CancellationToken ct)
    {
        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(locale, patient, age, TopicPurpose.Clinical);
        string allergies = patient.KnownAllergies.Count == 0 ? "NKDA" : string.Join(", ", patient.KnownAllergies);
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(locale, confirmedPediatric);

        string demographicsLines = patient.IsDemographicsConfirmed
            ? string.Create(CultureInfo.InvariantCulture, $"DOB: {patient.DateOfBirth:yyyy-MM-dd} ({age.Years}y)\nSex at Birth: {patient.SexAtBirth}\nMode: {age.Mode}")
            : "Demographics: Not yet confirmed (share in chat or upload a clinical report)";

        string body = string.Create(
            CultureInfo.InvariantCulture,
            $"{header}\n{demographicsLines}\nAllergies: {allergies}\nLanguage: {account.PreferredLanguageTag}\n\n{disclaimer}");

        _ = await _transport.SendTextMessageAsync(chatId, threadId, body, ct: ct).ConfigureAwait(false);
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
