using System.Diagnostics.CodeAnalysis;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Abstractions;
using Microsoft.Extensions.Logging;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private async Task<bool> TryHandleNaturalDirectSpecialistRequestAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile patient,
        string locale,
        string text,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!BotNaturalIntentRouter.TryGetDirectSpecialistRequest(text, out SpecialistPersonaKind targetPersona)
            || targetPersona == SpecialistPersonaKind.GeneralPhysician)
        {
            return false;
        }

        await RouteUserTurnToInstalledSpecialistTopicAsync(
            update, senderUserId, account, patient, targetPersona, locale, text, nowUtc, ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> TryHandleNaturalNutritionRequestAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile patient,
        string locale,
        string text,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!BotNaturalIntentRouter.IsNutritionRequest(text))
        {
            return false;
        }

        await RouteUserTurnToInstalledSpecialistTopicAsync(
            update, senderUserId, account, patient, SpecialistPersonaKind.Nutritionist, locale, text, nowUtc, ct).ConfigureAwait(false);
        return true;
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal natural-language router into dedicated specialist Forum Topic.")]
    private async Task RouteUserTurnToInstalledSpecialistTopicAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile patient,
        SpecialistPersonaKind targetPersona,
        string locale,
        string text,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SpecialistPersonaDescriptor descriptor = SpecialistPersonaRegistry.GetByPersona(targetPersona);
        int specialistThreadId = await EnsurePatientSpecialistTopicRouteAsync(
            update.ChatId, account.UserId, patient, descriptor, locale, nowUtc, ct).ConfigureAwait(false);

        TopicPatientRouteRecord? specialistRoute = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(account.UserId, patient.PatientId, descriptor.Purpose, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Specialist route '{descriptor.Purpose}' was not persisted.");

        string topicTitle = descriptor.ResolveTopicTitle(patient, locale);
        if (update.MessageThreadId != specialistThreadId)
        {
            string pointer = targetPersona == SpecialistPersonaKind.PersonalTrainer
                ? string.Empty
                : BotLocalizedTextCatalog.FormatSpecialistTopicPointerReply(topicTitle, specialistThreadId, locale);
            if (targetPersona == SpecialistPersonaKind.PersonalTrainer)
            {
                await SendTrainerTopicPointerReplyAsync(update.ChatId, update.MessageThreadId, topicTitle, specialistThreadId, locale, ct).ConfigureAwait(false);
            }
            else
            {
                _ = await ActiveTransport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, pointer, protectContent: true, ct: ct).ConfigureAwait(false);
            }
        }

        if (targetPersona == SpecialistPersonaKind.PersonalTrainer)
        {
            await HandlePersonalTrainerTopicTurnAsync(
                update with { MessageThreadId = specialistThreadId },
                senderUserId,
                account,
                patient,
                specialistRoute,
                locale,
                text,
                nowUtc,
                ct).ConfigureAwait(false);
            return;
        }

        await RunSpecialtyClinicalTurnAsync(
            update.ChatId,
            specialistThreadId,
            senderUserId,
            account.UserId,
            patient,
            targetPersona,
            text,
            locale,
            nowUtc,
            ct,
            sourceUpdateId: update.UpdateId,
            routeId: specialistRoute.RouteId).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Pre-delivery specialist referral topic creation and non-PHI audit logging.")]
    private async Task<(Dictionary<string, int> RoutedThreads, List<(SpecialistPersonaDescriptor Descriptor, int ThreadId, TopicPatientRouteRecord Route, SpecialistReferralDto Referral)> PendingInstalled)>
        PrepareSpecialistReferralsPreDeliveryAsync(
            SpecialistPersonaKind activePersona,
            IReadOnlyList<SpecialistReferralDto>? referrals,
            long chatId,
            int originThreadId,
            long senderUserId,
            Guid userId,
            PatientProfile patient,
            string locale,
            bool allowForumTopicCreation,
            CancellationToken ct)
    {
        var routedThreads = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = new List<(SpecialistPersonaDescriptor, int, TopicPatientRouteRecord, SpecialistReferralDto)>();

        if (activePersona != SpecialistPersonaKind.GeneralPhysician || referrals is not { Count: > 0 })
        {
            return (routedThreads, pending);
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        foreach (SpecialistReferralDto referral in referrals)
        {
            string code = SpecialistPersonaPromptCatalog.NormalizeRequestedSpecialtyCode(referral.RequestedSpecialtyCode);
            if (string.IsNullOrWhiteSpace(code) || string.Equals(code, "general_physician", StringComparison.Ordinal))
            {
                continue;
            }

            if (allowForumTopicCreation && SpecialistPersonaRegistry.TryResolveInstalledSpecialist(code, out SpecialistPersonaDescriptor? descriptor) && descriptor is not null)
            {
                (int specialistThreadId, TopicPatientRouteRecord route) = await ProvisionAndAuditInstalledReferralAsync(
                    chatId, senderUserId, userId, patient, descriptor, code, locale, nowUtc, ct).ConfigureAwait(false);
                routedThreads[code] = specialistThreadId;
                pending.Add((descriptor, specialistThreadId, route, referral));
            }
            else
            {
                await RecordUninstalledSpecialtyDemandAuditAsync(chatId, originThreadId, senderUserId, userId, patient.PatientId, code, nowUtc, ct)
                    .ConfigureAwait(false);
            }
        }

        return (routedThreads, pending);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Ensures installed specialist topic route and writes non-PHI referral audit event.")]
    private async Task<(int ThreadId, TopicPatientRouteRecord Route)> ProvisionAndAuditInstalledReferralAsync(
        long chatId,
        long senderUserId,
        Guid userId,
        PatientProfile patient,
        SpecialistPersonaDescriptor descriptor,
        string code,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        int threadId = await EnsurePatientSpecialistTopicRouteAsync(chatId, userId, patient, descriptor, locale, nowUtc, ct)
            .ConfigureAwait(false);
        TopicPatientRouteRecord route = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(userId, patient.PatientId, descriptor.Purpose, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Referred specialist route '{descriptor.Purpose}' was not found.");

        _ = await _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.SpecialistReferralRouted,
                Outcome: SecurityAuditOutcome.Allowed,
                ActorKind: SecurityAuditActorKind.SystemGuard,
                UserId: userId,
                TelegramUserId: senderUserId > 0 ? senderUserId : null,
                TelegramChatId: chatId,
                MessageThreadId: threadId,
                PatientId: patient.PatientId,
                DetailsJson: $"{{\"requested_specialty\":\"{code}\"}}"),
            ct).ConfigureAwait(false);

        LogInstalledSpecialistReferralRouted(_logger, code, threadId);
        return (threadId, route);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Appends non-PHI missing specialty demand audit and structured log event.")]
    private async Task RecordUninstalledSpecialtyDemandAuditAsync(
        long chatId,
        int originThreadId,
        long senderUserId,
        Guid userId,
        Guid patientId,
        string code,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        _ = await _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.UninstalledSpecialistReferralRequested,
                Outcome: SecurityAuditOutcome.Allowed,
                ActorKind: SecurityAuditActorKind.SystemGuard,
                UserId: userId,
                TelegramUserId: senderUserId > 0 ? senderUserId : null,
                TelegramChatId: chatId,
                MessageThreadId: originThreadId,
                PatientId: patientId,
                DetailsJson: $"{{\"requested_specialty\":\"{code}\"}}"),
            ct).ConfigureAwait(false);

        LogUninstalledSpecialtyDemandRecorded(_logger, code);
    }

    private async Task ExecuteInstalledSpecialistReferralTurnsAsync(
        long chatId,
        long senderUserId,
        Guid userId,
        PatientProfile patient,
        string locale,
        List<(SpecialistPersonaDescriptor Descriptor, int ThreadId, TopicPatientRouteRecord Route, SpecialistReferralDto Referral)> referrals,
        CancellationToken ct)
    {
        foreach ((SpecialistPersonaDescriptor descriptor, int specialistThreadId, TopicPatientRouteRecord route, SpecialistReferralDto referral) in referrals)
        {
            string handoffCard = BotLocalizedTextCatalog.FormatSpecialistReferralHandoffMarkdown(
                descriptor.PersonaKind, patient, referral, locale);
            _ = await ActiveTransport
                .SendRichMessageAsync(chatId, specialistThreadId, handoffCard, inlineKeyboard: null, protectContent: true, ct)
                .ConfigureAwait(false);

            DateTimeOffset followUpNow = _timeProvider.GetUtcNow();
            string handoffPrompt = BuildSpecialistHandoffPrompt(referral, locale);
            if (descriptor.PersonaKind == SpecialistPersonaKind.PersonalTrainer)
            {
                AccountRecord? account = await _controlPlane.GetAccountByIdAsync(userId, ct).ConfigureAwait(false);
                if (account is not null)
                {
                    var syntheticUpdate = new BotInboundUpdate(0L, chatId, true, senderUserId, specialistThreadId, handoffPrompt);
                    await HandlePersonalTrainerTopicTurnAsync(syntheticUpdate, senderUserId, account, patient, route, locale, handoffPrompt, followUpNow, ct)
                        .ConfigureAwait(false);
                }

                continue;
            }

            await RunSpecialtyClinicalTurnAsync(
                chatId,
                specialistThreadId,
                senderUserId,
                userId,
                patient,
                descriptor.PersonaKind,
                handoffPrompt,
                locale,
                followUpNow,
                ct,
                sourceUpdateId: 0L,
                routeId: route.RouteId).ConfigureAwait(false);
        }
    }

    private static string BuildSpecialistHandoffPrompt(SpecialistReferralDto referral, string locale)
    {
        string normalized = AiMedical.Harness.Localization.LanguageMirroringService.NormalizeLocale(locale);
        return normalized switch
        {
            AiMedical.Harness.Localization.LanguageMirroringService.EnglishLocale =>
                $"Initial specialist assessment following General Physician referral: {referral.ReferralReasonLocalized}. Clinical handoff: {referral.ClinicalHandoffSummary}",
            AiMedical.Harness.Localization.LanguageMirroringService.RussianLocale =>
                $"Первичная консультация по направлению Терапевта: {referral.ReferralReasonLocalized}. Клиническая сводка: {referral.ClinicalHandoffSummary}",
            AiMedical.Harness.Localization.LanguageMirroringService.CzechLocale =>
                $"Úvodní zhodnocení na základě předání od Praktického lékaře: {referral.ReferralReasonLocalized}. Klinické shrnutí: {referral.ClinicalHandoffSummary}",
            _ =>
                $"{referral.ReferralReasonLocalized} (\"{referral.ClinicalHandoffSummary}\")",
        };
    }

    [LoggerMessage(EventId = 4801, Level = LogLevel.Information, Message = "Routed General Physician referral to installed specialist '{SpecialtyCode}' in Forum Topic #{ThreadId}.")]
    private static partial void LogInstalledSpecialistReferralRouted(ILogger logger, string specialtyCode, int threadId);

    [LoggerMessage(EventId = 4802, Level = LogLevel.Information, Message = "Recorded missing specialty demand for uninstalled specialist '{SpecialtyCode}'.")]
    private static partial void LogUninstalledSpecialtyDemandRecorded(ILogger logger, string specialtyCode);
}
