using System.Globalization;
using System.Text;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Observability;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Repositories;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    /// <summary>
    /// Stages a Vision-LLM or ambiguous extraction draft and sends a compact Telegram HITL review card (<c>SPEC-10</c> Section 2.3).
    /// </summary>
    internal async Task<int> StageAndSendHitlExtractionCardAsync(
        AccountRecord account,
        PatientProfile activePatient,
        long chatId,
        int threadId,
        StagedExtractionDraftRecord draft,
        string locale,
        CancellationToken ct)
    {
        SqliteExtractionStagingRepository repo = new(_connectionFactory, _timeProvider);
        await repo.StageDraftAsync(account.UserId, account.VaultKdfSalt, draft, ct).ConfigureAwait(false);
        AiMedicalTelemetry.RecordHitlExtraction("staged");

        string cardText = FormatHitlCardBody(activePatient.DisplayName, draft, locale);
        string extStr = draft.ExtractionId.ToString("D");
        List<IReadOnlyList<BotInlineButton>> rows =
        [
            [
                new BotInlineButton(LocalizeHitlConfirmButton(locale), $"hitl:ok:{extStr}"),
                new BotInlineButton(LocalizeHitlDiscardButton(locale), $"hitl:drop:{extStr}"),
            ],
        ];

        BotInlineButton? tableMiniAppBtn = await TryProvisionHitlTableMiniAppButtonAsync(
            account, activePatient, chatId, threadId, draft, locale, ct).ConfigureAwait(false);
        if (tableMiniAppBtn is not null)
        {
            rows.Insert(0, [tableMiniAppBtn]);
        }

        return await _transport.SendTextMessageAsync(chatId, threadId, cardText, inlineKeyboard: rows, protectContent: true, ct: ct)
            .ConfigureAwait(false);
    }

    private async Task HandleHitlExtractionCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        string callbackData,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        string[] parts = callbackData.Split(':', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || !Guid.TryParseExact(parts[2], "D", out Guid extractionId))
        {
            return;
        }

        TopicPatientRouteRecord? route = await _controlPlane.ResolveActiveTopicRouteAsync(update.ChatId, update.MessageThreadId, ct).ConfigureAwait(false);
        if (route is null || route.UserId != account.UserId)
        {
            return;
        }

        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, route.PatientId, ct).ConfigureAwait(false);
        if (patient is null)
        {
            return;
        }

        bool discard = string.Equals(parts[1], "drop", StringComparison.Ordinal);
        if (!discard && !string.Equals(parts[1], "ok", StringComparison.Ordinal))
        {
            return;
        }

        await ProcessExtractionDecisionAsync(update, account, patient, locale, discard, extractionId, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private async Task ProcessExtractionDecisionAsync(
        BotInboundUpdate update,
        AccountRecord account,
        PatientProfile patient,
        string locale,
        bool discard,
        Guid extractionId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SqliteExtractionStagingRepository repo = new(_connectionFactory, _timeProvider);
        if (discard)
        {
            await repo.DiscardDraftAsync(account.UserId, account.VaultKdfSalt, patient.PatientId, extractionId, ct).ConfigureAwait(false);
            AiMedicalTelemetry.RecordHitlExtraction("discarded");
            _ = await _transport.SendTextMessageAsync(
                update.ChatId,
                update.MessageThreadId,
                LocalizeHitlDiscardedReply(locale),
                protectContent: true,
                ct: ct).ConfigureAwait(false);
            return;
        }

        SqlitePatientClinicalScope scope = CreateClinicalScope(account.UserId, patient, update.ChatId, update.MessageThreadId, locale);
        StandardizationEngine engine = new(TerminologyBundle.Default);
        int committed = await repo.ConfirmAndCommitDraftAsync(
            account.UserId,
            account.VaultKdfSalt,
            scope,
            patient.PatientId,
            extractionId,
            engine,
            DateOnly.FromDateTime(nowUtc.UtcDateTime),
            ct).ConfigureAwait(false);
        AiMedicalTelemetry.RecordHitlExtraction("confirmed");
        _ = await _transport.SendTextMessageAsync(
            update.ChatId,
            update.MessageThreadId,
            LocalizeHitlConfirmedReply(locale, committed, patient.DisplayName),
            protectContent: true,
            ct: ct).ConfigureAwait(false);
    }

    private static string FormatHitlCardBody(string patientName, StagedExtractionDraftRecord draft, string locale)
    {
        StringBuilder sb = new();
        sb.AppendLine(LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => $"Проверьте извлечённые показатели перед сохранением ({patientName}):",
            LanguageMirroringService.CzechLocale => $"Zkontrolujte extrahované hodnoty před uložením ({patientName}):",
            LanguageMirroringService.UkrainianLocale => $"Перевірте витягнуті показники перед збереженням ({patientName}):",
            LanguageMirroringService.GermanLocale => $"Überprüfen Sie die extrahierten Werte vor dem Speichern ({patientName}):",
            LanguageMirroringService.SpanishLocale => $"Revise los valores extraídos antes de guardar ({patientName}):",
            LanguageMirroringService.FrenchLocale => $"Vérifiez les valeurs extraites avant l'enregistrement ({patientName}) :",
            LanguageMirroringService.PolishLocale => $"Sprawdź wyodrębnione wartości przed zapisaniem ({patientName}):",
            LanguageMirroringService.ItalianLocale => $"Controllare i valori estratti prima del salvataggio ({patientName}):",
            LanguageMirroringService.PortugueseLocale => $"Reveja os valores extraídos antes de guardar ({patientName}):",
            _ => $"Review extracted values before saving ({patientName}):",
        });

        int shown = 0;
        foreach (TableExtractedReadingDraft r in draft.TableReadings)
        {
            if (shown >= 12)
            {
                break;
            }

            string flagSuffix = string.IsNullOrEmpty(r.PrintedFlagText) ? string.Empty : $" [{r.PrintedFlagText}]";
            string rowLine = string.Create(CultureInfo.InvariantCulture, $"• {r.NameText}: {r.ValueText} {r.UnitText}{flagSuffix}").TrimEnd();
            sb.AppendLine(rowLine);
            shown++;
        }

        foreach (ProseExtractedFactDraft f in draft.ProseFacts)
        {
            if (shown >= 15)
            {
                break;
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"• {f.NameText} ({f.Polarity})");
            shown++;
        }

        return sb.ToString().TrimEnd();
    }

    private static string LocalizeHitlConfirmButton(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Подтвердить всё",
            LanguageMirroringService.CzechLocale => "Potvrdit vše",
            LanguageMirroringService.UkrainianLocale => "Підтвердити все",
            LanguageMirroringService.GermanLocale => "Alle bestätigen",
            LanguageMirroringService.SpanishLocale => "Confirmar todo",
            LanguageMirroringService.FrenchLocale => "Tout confirmer",
            LanguageMirroringService.PolishLocale => "Potwierdź wszystko",
            LanguageMirroringService.ItalianLocale => "Conferma tutto",
            LanguageMirroringService.PortugueseLocale => "Confirmar tudo",
            _ => "Confirm All",
        };

    private static string LocalizeHitlDiscardButton(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Отклонить",
            LanguageMirroringService.CzechLocale => "Zahodit",
            LanguageMirroringService.UkrainianLocale => "Відхилити",
            LanguageMirroringService.GermanLocale => "Verwerfen",
            LanguageMirroringService.SpanishLocale => "Descartar",
            LanguageMirroringService.FrenchLocale => "Ignorer",
            LanguageMirroringService.PolishLocale => "Odrzuć",
            LanguageMirroringService.ItalianLocale => "Scarta",
            LanguageMirroringService.PortugueseLocale => "Descartar",
            _ => "Discard",
        };

    private static string LocalizeHitlDiscardedReply(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Черновик распознавания отклонён и не добавлен в медкарту.",
            LanguageMirroringService.CzechLocale => "Návrh extrakce byl zahozen a nebyl uložen do záznamu.",
            _ => "Extraction draft discarded without modifying the medical record.",
        };

    private static string LocalizeHitlConfirmedReply(string locale, int count, string name) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => string.Create(CultureInfo.InvariantCulture, $"Сохранено {count} стандартизированных записей в карту профиля {name}."),
            LanguageMirroringService.CzechLocale => string.Create(CultureInfo.InvariantCulture, $"Uloženo {count} standardizovaných záznamů do karty pacienta {name}."),
            _ => string.Create(CultureInfo.InvariantCulture, $"Committed {count} standardized observation(s) to {name}'s medical record."),
        };
}
