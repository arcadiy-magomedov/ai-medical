using System.Globalization;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Pdf;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Renders concise, scannable, zero-emoji Telegram Rich Markdown messages for clinical consultations and verified document uploads (ADR-012).
/// </summary>
internal static class RichMessageFormatter
{
    public static string FormatClinicalTurnMarkdown(
        PatientProfile patient,
        ExactClinicalAge age,
        ClinicalReply reply)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(reply.Locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        StringBuilder sb = new();

        AppendCompactContextBadge(sb, patient, age, confirmedPediatric, normalized);

        if (reply.EmergencyBanner is { } banner)
        {
            AppendBlankLineIfNotEmpty(sb);
            sb.AppendLine(CultureInfo.InvariantCulture, $"> **{banner}**");
        }

        AppendBlankLineIfNotEmpty(sb);
        sb.AppendLine(reply.Body);
        foreach (ClinicalSource source in reply.Sources)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{source.Label}]({source.Link})");
        }

        if (reply.Disclaimer is { } disclaimer)
        {
            AppendCollapsibleNotice(sb, normalized, disclaimer);
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatDocumentIngestionMarkdown(
        PatientProfile patient,
        ExactClinicalAge age,
        ExtractedClinicalPdfDocument extracted,
        IReadOnlyList<LabObservationRecord> observations,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        StringBuilder sb = new();

        string heading = normalized switch
        {
            LanguageMirroringService.RussianLocale => $"### Клинический отчёт сохранён — {patient.DisplayName}",
            LanguageMirroringService.CzechLocale => $"### Klinická zpráva uložena — {patient.DisplayName}",
            LanguageMirroringService.UkrainianLocale => $"### Клінічний звіт збережено — {patient.DisplayName}",
            LanguageMirroringService.GermanLocale => $"### Klinischer Bericht gespeichert — {patient.DisplayName}",
            LanguageMirroringService.SpanishLocale => $"### Informe clínico verificado — {patient.DisplayName}",
            LanguageMirroringService.FrenchLocale => $"### Rapport médical vérifié — {patient.DisplayName}",
            LanguageMirroringService.PolishLocale => $"### Raport kliniczny zapisany — {patient.DisplayName}",
            LanguageMirroringService.ItalianLocale => $"### Referto clinico salvato — {patient.DisplayName}",
            LanguageMirroringService.PortugueseLocale => $"### Relatório clínico verificado — {patient.DisplayName}",
            _ => $"### Clinical Report Verified — {patient.DisplayName}",
        };
        sb.AppendLine(heading);

        if (observations.Count > 0)
        {
            sb.AppendLine(FormatLabAcknowledgement(observations.Count, normalized));
            ClinicalRedFlagDetectionResult flags = ClinicalRedFlagDetector.Detect(
                null, age, observations, patient.DateOfBirth);
            if (flags.HasPanicLabThreshold)
            {
                sb.AppendLine(SafetyDisclaimers.GetEmergencyClinicalBanner(normalized, flags.TriggerCodes));
                foreach (LabObservationRecord lab in observations.Where(o => flags.TriggeringObservationIds.Contains(o.ObservationId)))
                {
                    string label = lab.CanonicalAnalyteNameEn ?? lab.RawAnalyteName;
                    string? unit = lab.CanonicalUcumUnit?.Value ?? lab.RawUnit;
                    sb.AppendLine(CultureInfo.InvariantCulture, $"{label}: {lab.NumericValueCanonical ?? lab.NumericValueRaw} {unit}");
                }
            }
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine(FormatNonLabSummaryLine(extracted.RedactedLines.Count, normalized));
        }

        AppendCollapsibleNotice(sb, normalized, SafetyDisclaimers.GetClinicalDisclaimer(normalized, confirmedPediatric));
        return sb.ToString().TrimEnd();
    }

    private static void AppendCompactContextBadge(
        StringBuilder sb,
        PatientProfile patient,
        ExactClinicalAge age,
        bool confirmedPediatric,
        string normalizedLocale)
    {
        if (confirmedPediatric)
        {
            string badge = SafetyDisclaimers.GetPediatricBadge(normalizedLocale);
            sb.AppendLine(CultureInfo.InvariantCulture, $"*{patient.DisplayName} ({age.Years}y) | {badge}*");
            return;
        }

        if (patient.Relationship != PatientRelationship.Self)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"*{patient.DisplayName}*");
        }
    }

    private static void AppendBlankLineIfNotEmpty(StringBuilder sb)
    {
        if (sb.Length > 0)
        {
            sb.AppendLine();
        }
    }

    private static string FormatLabAcknowledgement(int count, string normalizedLocale)
    {
        string countText = count.ToString(CultureInfo.InvariantCulture);
        return normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => $"Сохранено показателей: {countText}. Могу сравнить их с прошлыми анализами.",
            LanguageMirroringService.CzechLocale => $"Počet uložených výsledků: {countText}. Můžu je porovnat s předchozími.",
            LanguageMirroringService.UkrainianLocale => $"Збережено показників: {countText}. Можу порівняти їх з попередніми.",
            LanguageMirroringService.GermanLocale => $"Gespeicherte Laborwerte: {countText}. Ich kann sie mit früheren Werten vergleichen.",
            LanguageMirroringService.SpanishLocale => $"Resultados guardados: {countText}. Puedo compararlos con los anteriores.",
            LanguageMirroringService.FrenchLocale => $"Résultats enregistrés : {countText}. Je peux les comparer aux précédents.",
            LanguageMirroringService.PolishLocale => $"Zapisane wyniki: {countText}. Mogę je porównać z poprzednimi.",
            LanguageMirroringService.ItalianLocale => $"Risultati salvati: {countText}. Posso confrontarli con i precedenti.",
            LanguageMirroringService.PortugueseLocale => $"Resultados guardados: {countText}. Posso compará-los com os anteriores.",
            _ => $"Lab results saved: {countText}. I can compare them with your earlier results.",
        };
    }

    private static string FormatNonLabSummaryLine(int redactedLineCount, string normalizedLocale)
    {
        if (redactedLineCount > 0)
        {
            string countText = redactedLineCount.ToString(CultureInfo.InvariantCulture);
            return normalizedLocale switch
            {
                LanguageMirroringService.RussianLocale => $"Клинический документ ({countText} строк) сохранён в зашифрованной карте. Вы можете задать любые вопросы по заключению.",
                LanguageMirroringService.CzechLocale => $"Klinický dokument ({countText} řádků) byl uložen do šifrované dokumentace. Můžete položit libovolný dotaz k nálezu.",
                _ => $"Clinical document text ({countText} lines) stored in your encrypted medical record. Ask any question about its findings.",
            };
        }

        return normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => "Клинический файл сохранён в зашифрованной карте (текстовый слой или табличные анализы не обнаружены).",
            LanguageMirroringService.CzechLocale => "Klinický soubor byl uložen do šifrované dokumentace (nebyl nalezen textový ani laboratorní obsah).",
            _ => "Clinical file stored in your encrypted medical record (no structured laboratory rows or text layer detected).",
        };
    }

    private static void AppendCollapsibleNotice(
        StringBuilder sb,
        string normalizedLocale,
        string disclaimer)
    {
        string summaryLabel = normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => "Клиническое уведомление",
            LanguageMirroringService.CzechLocale => "Klinické upozornění",
            LanguageMirroringService.UkrainianLocale => "Клінічне повідомлення",
            LanguageMirroringService.GermanLocale => "Klinischer Hinweis",
            LanguageMirroringService.SpanishLocale => "Aviso clínico",
            LanguageMirroringService.FrenchLocale => "Avis clinique",
            LanguageMirroringService.PolishLocale => "Informacja kliniczna",
            LanguageMirroringService.ItalianLocale => "Avviso clinico",
            LanguageMirroringService.PortugueseLocale => "Aviso clínico",
            _ => "Clinical Notice",
        };

        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"<details><summary>{summaryLabel}</summary>");
        sb.AppendLine();
        sb.AppendLine(disclaimer);
        sb.AppendLine("</details>");
    }

}
