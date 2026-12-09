using System.Globalization;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private IManagedBotHostManager? _managedBotHostManager;

    /// <summary>
    /// Attaches the runtime <see cref="IManagedBotHostManager"/> so newly created Managed Specialist Bots
    /// begin polling immediately without restarting the daemon.
    /// </summary>
    /// <param name="manager">Managed bot host manager.</param>
    public void AttachManagedBotHostManager(IManagedBotHostManager manager) =>
        _managedBotHostManager = manager;

    private async Task HandleManagedBotUpdatedAsync(
        BotInboundUpdate update,
        ManagedBotUpdatePayload payload,
        AccountRecord account,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SpecialistPersonaKind inferredPersona = SpecialistPersonaRegistry.InferPersonaFromManagedBotMetadata(
            payload.BotUsername,
            payload.BotDisplayName);

        ManagedSpecialistBotRecord persisted = await _controlPlane.UpsertManagedSpecialistBotAsync(
            new UpsertManagedSpecialistBotRequest(
                BotRecordId: UuidV7.NewUuidV7(nowUtc),
                UserId: account.UserId,
                OwnerTelegramUserId: payload.OwnerTelegramUserId,
                ManagedBotUserId: payload.ManagedBotUserId,
                BotUsername: payload.BotUsername,
                BotDisplayName: string.IsNullOrWhiteSpace(payload.BotDisplayName) ? payload.BotUsername : payload.BotDisplayName,
                PersonaKind: inferredPersona,
                TimestampUtc: nowUtc),
            ct).ConfigureAwait(false);

        if (_managedBotHostManager is not null)
        {
            await _managedBotHostManager.EnsureManagedBotWorkerRunningAsync(persisted, ct).ConfigureAwait(false);
        }

        string personaTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(persisted.PersonaKind, locale);
        string markdown = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                $"### Специализированный бот подключён\n\n- **{personaTitle}**: @{persisted.BotUsername}\n- Доступ ограничен только для владельца аккаунта.\n- Локальные специалисты (терапевт, тренер, нутрициолог, диабетолог) могут консультироваться друг с другом по вашей зашифрованной карте.",
            LanguageMirroringService.CzechLocale =>
                $"### Specializovaný bot připojen\n\n- **{personaTitle}**: @{persisted.BotUsername}\n- Přístup je omezen pouze na vlastníka účtu.\n- Lokální specialisté (lékař, trenér, nutriční specialista, diabetolog) spolu mohou konzultovat v rámci vaší šifrované dokumentace.",
            _ =>
                $"### Managed Specialist Bot Ready\n\n- **{personaTitle}**: @{persisted.BotUsername}\n- Access restricted exclusively to the account owner.\n- Local specialists (General Physician, Personal Trainer, Nutritionist, Diabetologist) can collaborate in-process over your encrypted record.",
        };

        IReadOnlyList<IReadOnlyList<BotInlineButton>> buttons =
        [
            [BotInlineButton.FromUrl($"Open {personaTitle} (@{persisted.BotUsername})", $"https://t.me/{persisted.BotUsername}")],
        ];

        _ = await ActiveTransport
            .SendRichMessageAsync(update.ChatId, messageThreadId: 0, markdown, buttons, protectContent: true, ct)
            .ConfigureAwait(false);
    }

    private async Task HandleAgentsCommandAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        PatientProfile? selfProfile = (await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false))
            .FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
        if (selfProfile is null)
        {
            return;
        }

        IReadOnlyList<ManagedSpecialistBotRecord> managedBots = await _controlPlane
            .ListManagedSpecialistBotsAsync(account.UserId, activeOnly: true, ct)
            .ConfigureAwait(false);

        BotIdentityDto? coordinator = await ResolveCoordinatorIdentityAsync(ct).ConfigureAwait(false);
        string coordinatorUsername = coordinator?.Username ?? string.Empty;
        bool canManageBots = coordinator?.CanManageBots ?? false;

        (string markdown, IReadOnlyList<IReadOnlyList<BotInlineButton>> keyboard) =
            RichMessageFormatter.BuildManagedAgentsCard(coordinatorUsername, selfProfile, managedBots, canManageBots, locale);

        _ = await ActiveTransport
            .SendRichMessageAsync(update.ChatId, update.MessageThreadId, markdown, keyboard.Count > 0 ? keyboard : null, protectContent: true, ct)
            .ConfigureAwait(false);
    }

    private async Task HandleHelpCommandAsync(
        BotInboundUpdate update,
        string locale,
        CancellationToken ct)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string markdown = normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                "### Справка — Локальные специалисты\n\n" +
                "- **General Physician** — анализы, загрузка PDF/снимков, клиническая история и графики.\n" +
                "- **Personal Trainer** — программы тренировок, дневник подходов и графики прогресса.\n" +
                "- **Nutritionist** — рацион и нутритивная поддержка с учётом анализов и нагрузок.\n" +
                "- **Diabetologist** — гликемический профиль, HbA1c, инсулинорезистентность и риски.\n\n" +
                "Напишите, что хотите узнать или сделать. Можно попросить совета другого специалиста, показать динамику показателя или остановить текущую задачу обычным сообщением.",
            LanguageMirroringService.CzechLocale =>
                "### Nápověda — Lokální specialisté\n\n" +
                "- **General Physician** — laboratorní zprávy (PDF/snímky), anamnéza a grafy.\n" +
                "- **Personal Trainer** — tréninkové plány, deník sérií a grafy pokroku.\n" +
                "- **Nutritionist** — výživa a makra sladěná s laboratorními nálezy a tréninkem.\n" +
                "- **Diabetologist** — glykemické trendy, HbA1c a kardiometabolická rizika.\n\n" +
                "Napište, co potřebujete. Můžete požádat o názor jiného specialisty, zobrazit vývoj hodnoty nebo zastavit probíhající úlohu běžnou zprávou.",
            _ =>
                "### Care Team Help — Local Specialists\n\n" +
                "- **General Physician** — clinical consultation, lab PDF/image analysis, history, and charts.\n" +
                "- **Personal Trainer** — strength programming, workout logging, and progression charts.\n" +
                "- **Nutritionist** — evidence-based nutrition aligned with lab markers and training load.\n" +
                "- **Diabetologist** — glycemic control, HbA1c trends, insulin resistance, and cardiometabolic risk.\n\n" +
                "Tell me what you need in an ordinary message. You can ask for another specialist's opinion, request a biomarker trend, or stop a running task conversationally.",
        };

        _ = await ActiveTransport
            .SendRichMessageAsync(update.ChatId, update.MessageThreadId, markdown, inlineKeyboard: null, protectContent: true, ct)
            .ConfigureAwait(false);
    }

    private async Task HandleTopicAddCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        string data,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await ActiveTransport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        string rawPersona = data["topic:add:".Length..];
        if (!SpecialistPersonaPromptCatalog.TryParsePersonaAlias(rawPersona, out SpecialistPersonaKind persona))
        {
            return;
        }

        PatientProfile? selfProfile = (await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false))
            .FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
        if (selfProfile is null)
        {
            return;
        }

        SpecialistPersonaDescriptor descriptor = SpecialistPersonaRegistry.GetByPersona(persona);
        int threadId = await EnsureSelfSpecialistTopicRouteAsync(
            update.ChatId,
            account.UserId,
            selfProfile,
            descriptor,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);

        BotIdentityDto? coordinator = await ResolveCoordinatorIdentityAsync(ct).ConfigureAwait(false);
        string personaTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(persona, locale);
        string replyMarkdown = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => $"### {personaTitle}\n\nВыделенная тема готова (тема #{threadId}).",
            LanguageMirroringService.CzechLocale => $"### {personaTitle}\n\nVyhrazené vlákno je připraveno (vlákno #{threadId}).",
            _ => $"### {personaTitle}\n\nDedicated private-chat topic is ready (topic #{threadId}).",
        };

        IReadOnlyList<IReadOnlyList<BotInlineButton>>? buttons = string.IsNullOrWhiteSpace(coordinator?.Username)
            ? null
            : [[BotInlineButton.FromUrl($"Open {personaTitle}", $"https://t.me/{coordinator.Username.TrimStart('@')}/{threadId}")]];

        _ = await ActiveTransport
            .SendRichMessageAsync(update.ChatId, update.MessageThreadId, replyMarkdown, buttons, protectContent: true, ct)
            .ConfigureAwait(false);
    }

    private Task<int> EnsureSelfSpecialistTopicRouteAsync(
        long chatId,
        Guid userId,
        PatientProfile selfProfile,
        SpecialistPersonaDescriptor descriptor,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct) =>
        EnsurePatientSpecialistTopicRouteAsync(chatId, userId, selfProfile, descriptor, locale, nowUtc, ct);

    private async Task<int> EnsurePatientSpecialistTopicRouteAsync(
        long chatId,
        Guid userId,
        PatientProfile patient,
        SpecialistPersonaDescriptor descriptor,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (descriptor.Purpose == TopicPurpose.PersonalTrainer)
        {
            string trainerTitle = descriptor.ResolveTopicTitle(patient, locale);
            (int trainerThreadId, bool createdTrainer) = await EnsurePersonalTrainerTopicRouteAsync(
                chatId, userId, patient, trainerTitle, nowUtc, ct).ConfigureAwait(false);
            if (createdTrainer)
            {
                await SendAndPinTrainerWelcomeCardAsync(chatId, userId, patient, trainerThreadId, pinMessage: true, locale, ct)
                    .ConfigureAwait(false);
            }

            return trainerThreadId;
        }

        TopicPatientRouteRecord? existing = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(userId, patient.PatientId, descriptor.Purpose, ct)
            .ConfigureAwait(false);
        if (existing is { RouteStatus: TopicRouteStatus.Active, MessageThreadId: > 0 })
        {
            return existing.MessageThreadId;
        }

        string title = descriptor.ResolveTopicTitle(patient, locale);
        int threadId = await ActiveTransport
            .CreateForumTopicAsync(chatId, title, descriptor.TopicIconColor, ct)
            .ConfigureAwait(false);
        if (threadId <= 0)
        {
            throw new InvalidOperationException($"CreateForumTopicAsync must return MessageThreadId > 0 for '{descriptor.PersonaKind}'.");
        }

        _ = await _controlPlane.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(
                RouteId: UuidV7.NewUuidV7(nowUtc),
                UserId: userId,
                TelegramChatId: chatId,
                MessageThreadId: threadId,
                PatientId: patient.PatientId,
                Relationship: patient.Relationship,
                TopicPurpose: descriptor.Purpose,
                TimestampUtc: nowUtc),
            ct).ConfigureAwait(false);

        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        if (descriptor.Purpose == TopicPurpose.Clinical)
        {
            await SendAndPinGeneralistWelcomeAsync(chatId, threadId, patient, age, locale, ct).ConfigureAwait(false);
        }
        else
        {
            await SendAndPinSpecialtyWelcomeAsync(chatId, threadId, patient, age, descriptor.PersonaKind, locale, ct).ConfigureAwait(false);
        }

        return threadId;
    }

    private async Task SendAndPinSpecialtyWelcomeAsync(
        long chatId,
        int threadId,
        PatientProfile selfProfile,
        ExactClinicalAge age,
        SpecialistPersonaKind persona,
        string locale,
        CancellationToken ct)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string title = SpecialistPersonaPromptCatalog.GetDisplayTitle(persona, normalized);
        bool confirmedPediatric = selfProfile.IsDemographicsConfirmed && age.IsPediatric;
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(normalized, confirmedPediatric);
        string body = normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"### {title} — {selfProfile.DisplayName}\n\nЗадайте вопрос в свободной форме. Специалист видит вашу зашифрованную карту и при необходимости консультируется с другими локальными специалистами.\n\n<details><summary>Клиническое уведомление</summary>\n\n{disclaimer}\n</details>",
            LanguageMirroringService.CzechLocale =>
                $"### {title} — {selfProfile.DisplayName}\n\nNapište svůj dotaz. Specialista pracuje s vaší šifrovanou dokumentací a v případě potřeby konzultuje s ostatními lokálními specialisty.\n\n<details><summary>Klinické upozornění</summary>\n\n{disclaimer}\n</details>",
            _ =>
                $"### {title} — {selfProfile.DisplayName}\n\nAsk any question directly. This specialist reviews your encrypted record and collaborates locally with your other specialists when helpful.\n\n<details><summary>Clinical Notice</summary>\n\n{disclaimer}\n</details>",
        };

        int sentId = await ActiveTransport
            .SendRichMessageAsync(chatId, threadId, body, inlineKeyboard: null, protectContent: true, ct)
            .ConfigureAwait(false);
        await ActiveTransport.PinChatMessageIfPossibleAsync(chatId, sentId, ct).ConfigureAwait(false);
    }

    private async Task HandleConsultCommandAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        string locale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        string args = ExtractCommandArguments(trimmedText, "/consult");
        string[] parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || !SpecialistPersonaPromptCatalog.TryParsePersonaAlias(parts[0], out SpecialistPersonaKind targetPersona))
        {
            string usage = LanguageMirroringService.NormalizeLocale(locale) switch
            {
                LanguageMirroringService.RussianLocale => "Использование: `/consult <general_physician|personal_trainer|nutritionist|diabetologist> <ваш вопрос>`",
                LanguageMirroringService.CzechLocale => "Použití: `/consult <general_physician|personal_trainer|nutritionist|diabetologist> <váš dotaz>`",
                _ => "Usage: `/consult <general_physician|personal_trainer|nutritionist|diabetologist> <your question>`",
            };
            _ = await ActiveTransport.SendRichMessageAsync(update.ChatId, update.MessageThreadId, usage, inlineKeyboard: null, protectContent: true, ct).ConfigureAwait(false);
            return;
        }

        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        PatientProfile? patient = await ResolvePatientForThreadOrSelfAsync(account.UserId, update.ChatId, update.MessageThreadId, ct).ConfigureAwait(false);
        if (patient is null)
        {
            return;
        }

        if (targetPersona == SpecialistPersonaKind.PersonalTrainer)
        {
            TopicPatientRouteRecord trainerRoute = await ResolveOrSynthesizeTrainerRouteAsync(account.UserId, update.ChatId, update.MessageThreadId, patient, nowUtc, ct).ConfigureAwait(false);
            await HandlePersonalTrainerTopicTurnAsync(update, senderUserId, account, patient, trainerRoute, locale, parts[1], nowUtc, ct).ConfigureAwait(false);
            return;
        }

        await RunSpecialtyClinicalTurnAsync(update.ChatId, update.MessageThreadId, senderUserId, account.UserId, patient, targetPersona, parts[1], locale, nowUtc, ct).ConfigureAwait(false);
    }

    private async Task DispatchDedicatedManagedBotTurnAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        SpecialistPersonaKind dedicatedPersona,
        string detectedLocale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await MedicalVaultSchemaMigrator
            .ProvisionAndMigrateUserVaultAsync(account.UserId, _connectionFactory, _timeProvider, ct)
            .ConfigureAwait(false);

        PatientProfile? selfProfile = (await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false))
            .FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
        if (selfProfile is null)
        {
            return;
        }

        SpecialistPersonaDescriptor descriptor = SpecialistPersonaRegistry.GetByPersona(dedicatedPersona);
        if (update.WebAppDataJson is not null)
        {
            await HandleInboundWebAppDataAsync(
                update, senderUserId, account, selfProfile, descriptor.Purpose, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        if (IsCommandMatch(trimmedText, "/whoami") || IsCommandMatch(trimmedText, "/start"))
        {
            await SendWhoAmICardAsync(update.ChatId, update.MessageThreadId, account, selfProfile, descriptor.Purpose, detectedLocale, ct)
                .ConfigureAwait(false);
            return;
        }

        if (dedicatedPersona == SpecialistPersonaKind.PersonalTrainer)
        {
            TopicPatientRouteRecord trainerRoute = await ResolveOrSynthesizeTrainerRouteAsync(account.UserId, update.ChatId, update.MessageThreadId, selfProfile, nowUtc, ct).ConfigureAwait(false);
            if (update.DocumentAttachment is not null)
            {
                await RefuseTrainerTopicUploadAsync(update, account, trainerRoute, detectedLocale, ct).ConfigureAwait(false);
                return;
            }

            await HandlePersonalTrainerTopicTurnAsync(update, senderUserId, account, selfProfile, trainerRoute, detectedLocale, trimmedText, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        TopicPatientRouteRecord clinicalRoute = new(
            routeId: UuidV7.NewUuidV7(nowUtc),
            userId: account.UserId,
            telegramChatId: update.ChatId,
            messageThreadId: update.MessageThreadId > 0 ? update.MessageThreadId : 0,
            patientId: selfProfile.PatientId,
            topicPurpose: TopicPurpose.Clinical,
            routeStatus: TopicRouteStatus.Active,
            createdAtUtc: nowUtc,
            updatedAtUtc: nowUtc);

        await HandleClinicalTopicTurnAsync(update, senderUserId, account, selfProfile, clinicalRoute, dedicatedPersona, detectedLocale, trimmedText, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private async Task<LocalPersonaConsultationHub> CreateConsultationHubAsync(
        Guid userId,
        PatientProfile patient,
        long chatId,
        int fallbackThreadId,
        string locale,
        IReadOnlySet<string> knownPatientNames,
        ITurnProgressSink? progressSink,
        CancellationToken ct)
    {
        IReadOnlyList<TopicPatientRouteRecord> routes = await _controlPlane.ListTopicRoutesByUserAsync(userId, ct).ConfigureAwait(false);
        int clinicalThread = routes.FirstOrDefault(r => r.PatientId == patient.PatientId && r.TopicPurpose == TopicPurpose.Clinical && r.RouteStatus == TopicRouteStatus.Active)?.MessageThreadId
            ?? (fallbackThreadId >= 0 ? fallbackThreadId : 0);
        int trainerThread = routes.FirstOrDefault(r => r.PatientId == patient.PatientId && r.TopicPurpose == TopicPurpose.PersonalTrainer && r.RouteStatus == TopicRouteStatus.Active)?.MessageThreadId
            ?? (fallbackThreadId > 0 ? fallbackThreadId : 1);

        return new LocalPersonaConsultationHub(
            _clinicalOrchestrator,
            _trainerOrchestrator,
            _connectionFactory,
            _timeProvider,
            userId,
            patient,
            chatId,
            clinicalThread,
            trainerThread,
            locale,
            knownPatientNames,
            progressSink);
    }

    private async Task<PatientProfile?> ResolvePatientForThreadOrSelfAsync(
        Guid userId,
        long chatId,
        int threadId,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? route = await _controlPlane.ResolveActiveTopicRouteAsync(chatId, threadId, ct).ConfigureAwait(false);
        if (route is not null && route.UserId == userId)
        {
            PatientProfile? routed = await _medicalVault.GetPatientByIdAsync(userId, route.PatientId, ct).ConfigureAwait(false);
            if (routed is not null)
            {
                return routed;
            }
        }

        return (await _medicalVault.ListHouseholdPatientsAsync(userId, includeArchived: false, ct).ConfigureAwait(false))
            .FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
    }

    private async Task<TopicPatientRouteRecord> ResolveOrSynthesizeTrainerRouteAsync(
        Guid userId,
        long chatId,
        int threadId,
        PatientProfile patient,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? existing = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(userId, patient.PatientId, TopicPurpose.PersonalTrainer, ct)
            .ConfigureAwait(false);
        if (existing is { RouteStatus: TopicRouteStatus.Active, MessageThreadId: > 0 })
        {
            return existing;
        }

        return new TopicPatientRouteRecord(
            routeId: UuidV7.NewUuidV7(nowUtc),
            userId: userId,
            telegramChatId: chatId,
            messageThreadId: threadId > 0 ? threadId : 1,
            patientId: patient.PatientId,
            topicPurpose: TopicPurpose.PersonalTrainer,
            routeStatus: TopicRouteStatus.Active,
            createdAtUtc: nowUtc,
            updatedAtUtc: nowUtc);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort bot identity probe for optional URL buttons.")]
    private async Task<BotIdentityDto?> ResolveCoordinatorIdentityAsync(CancellationToken ct)
    {
        if (_managedBotHostManager?.CoordinatorIdentity is BotIdentityDto cached)
        {
            return cached;
        }

        try
        {
            return await _transport.GetMeAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static string FormatGenerationStoppedNotice(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Генерация ответа остановлена.",
            LanguageMirroringService.CzechLocale => "Generování odpovědi bylo zastaveno.",
            _ => "Response generation stopped.",
        };
}
