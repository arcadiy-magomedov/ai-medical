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
        ClinicalTurnResultDto result,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        StringBuilder sb = new();

        AppendCompactContextBadge(sb, patient, age, confirmedPediatric, normalized);

        if (result.Advice.EmergencyEscalationTriggered)
        {
            string banner = result.Advice.EmergencyEscalationBanner
                ?? SafetyDisclaimers.GetEmergencyClinicalBanner(normalized, result.RedFlags.TriggerCodes);
            AppendBlankLineIfNotEmpty(sb);
            sb.AppendLine(CultureInfo.InvariantCulture, $"> **{banner}**");
        }

        if (result.Advice.PremiseEvaluation is { } premise && !string.IsNullOrWhiteSpace(premise.ExplanationLocalized))
        {
            AppendBlankLineIfNotEmpty(sb);
            sb.AppendLine(CultureInfo.InvariantCulture, $"> {premise.ExplanationLocalized}");
        }

        AppendScannableClaims(sb, result.Advice.Claims);

        if (result.Advice.ClarifyingQuestions.Count > 0)
        {
            AppendBlankLineIfNotEmpty(sb);
            sb.AppendLine(FormatFollowUpQuestionsHeading(normalized));
            foreach (string question in result.Advice.ClarifyingQuestions)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {question}");
            }
        }

        string disclaimer = string.IsNullOrWhiteSpace(result.Advice.DisclaimerText)
            ? SafetyDisclaimers.GetClinicalDisclaimer(normalized, confirmedPediatric)
            : result.Advice.DisclaimerText;
        AppendCollapsibleNotice(sb, normalized, disclaimer);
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
            AppendBiomarkerMarkdownTable(sb, observations, normalized);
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

    private static void AppendScannableClaims(StringBuilder sb, IReadOnlyList<ClinicalClaimDto> claims)
    {
        if (claims.Count == 0)
        {
            return;
        }

        int startIndex = 0;
        if (claims[0].Section == ClinicalAdviceSection.Summary)
        {
            AppendBlankLineIfNotEmpty(sb);
            sb.AppendLine(claims[0].Statement);
            startIndex = 1;
        }

        if (startIndex < claims.Count)
        {
            AppendBlankLineIfNotEmpty(sb);
            for (int i = startIndex; i < claims.Count; i++)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {claims[i].Statement}");
            }
        }
    }

    private static void AppendBlankLineIfNotEmpty(StringBuilder sb)
    {
        if (sb.Length > 0)
        {
            sb.AppendLine();
        }
    }

    private static void AppendBiomarkerMarkdownTable(
        StringBuilder sb,
        IReadOnlyList<LabObservationRecord> observations,
        string normalizedLocale)
    {
        string countText = observations.Count.ToString(CultureInfo.InvariantCulture);
        sb.AppendLine();
        sb.AppendLine(normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => $"Извлечено лабораторных показателей: {countText}.",
            LanguageMirroringService.CzechLocale => $"Extrahováno laboratorních položek: {countText}.",
            _ => $"Normalized laboratory observations: {countText}.",
        });
        sb.AppendLine();
        sb.AppendLine("| Analyte | Value | Flag |");
        sb.AppendLine("| --- | --- | --- |");

        foreach (LabObservationRecord obs in observations.Take(12))
        {
            string label = EscapeMarkdownCell(obs.CanonicalAnalyteNameEn ?? obs.RawAnalyteName);
            string val = obs.NumericValueCanonical?.ToString("0.###", CultureInfo.InvariantCulture) ?? obs.QualitativeValue ?? "-";
            string unit = obs.CanonicalUcumUnit?.Value ?? obs.RawUnit ?? string.Empty;
            string valueText = string.IsNullOrWhiteSpace(unit) ? val : $"{val} {unit}";
            string flag = obs.EvaluatedAbnormalFlag == LabAbnormalityClassification.Normal
                ? "Normal"
                : obs.EvaluatedAbnormalFlag.ToString();
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {label} | {EscapeMarkdownCell(valueText)} | {flag} |");
        }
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

    private static string FormatFollowUpQuestionsHeading(string normalizedLocale) =>
        normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => "**Уточняющие вопросы**",
            LanguageMirroringService.CzechLocale => "**Doplňující otázky**",
            LanguageMirroringService.UkrainianLocale => "**Уточнювальні запитання**",
            LanguageMirroringService.GermanLocale => "**Rückfragen**",
            LanguageMirroringService.SpanishLocale => "**Preguntas de seguimiento**",
            LanguageMirroringService.FrenchLocale => "**Questions complémentaires**",
            LanguageMirroringService.PolishLocale => "**Pytania uzupełniające**",
            LanguageMirroringService.ItalianLocale => "**Domande di approfondimento**",
            LanguageMirroringService.PortugueseLocale => "**Perguntas de acompanhamento**",
            _ => "**Follow-up Questions**",
        };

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

    private static string EscapeMarkdownCell(string text) =>
        text.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
}
