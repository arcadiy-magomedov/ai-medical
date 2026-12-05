using System.Globalization;
using System.Text;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Training;
using AiMedical.Storage.Pdf;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Renders clean, zero-emoji Telegram Rich Markdown messages (headings, structured tables, collapsible details panels,
/// and 1-tap topic/bot navigation buttons) for all local specialist personas (ADR-012).
/// </summary>
internal static class RichMessageFormatter
{
    public static string FormatClinicalTurnMarkdown(
        SpecialistPersonaKind persona,
        PatientProfile patient,
        ExactClinicalAge age,
        ClinicalTurnResultDto result,
        IReadOnlyList<SpecialistConsultationRecord>? consultations,
        string locale,
        IReadOnlyDictionary<string, int>? routedInstalledReferralThreads = null)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        string personaTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(persona, normalized);
        StringBuilder sb = new();

        sb.AppendLine(CultureInfo.InvariantCulture, $"### {personaTitle} — {patient.DisplayName}");
        AppendContextMetaLine(sb, patient, age, confirmedPediatric, normalized);

        if (result.Advice.EmergencyEscalationTriggered)
        {
            string banner = result.Advice.EmergencyEscalationBanner
                ?? SafetyDisclaimers.GetEmergencyClinicalBanner(normalized, result.RedFlags.TriggerCodes);
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"> **{banner}**");
        }

        if (result.Advice.PremiseEvaluation is { } premise && !string.IsNullOrWhiteSpace(premise.ExplanationLocalized))
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"> {premise.ExplanationLocalized}");
        }

        if (result.Advice.Claims.Count > 0)
        {
            sb.AppendLine();
            foreach (ClinicalClaimDto claim in result.Advice.Claims)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {claim.Statement}");
            }
        }

        if (result.Advice.ClarifyingQuestions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(FormatFollowUpQuestionsHeading(normalized));
            foreach (string question in result.Advice.ClarifyingQuestions)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {question}");
            }
        }

        AppendSpecialistReferralsSection(sb, result.Advice.SpecialistReferrals, result.Advice.ClarifyingQuestions, routedInstalledReferralThreads, normalized);
        AppendConsultationsDetailsBlock(sb, consultations, normalized);

        string disclaimer = string.IsNullOrWhiteSpace(result.Advice.DisclaimerText)
            ? SafetyDisclaimers.GetClinicalDisclaimer(normalized, confirmedPediatric)
            : result.Advice.DisclaimerText;
        AppendCollapsibleNotice(sb, normalized, isTrainer: false, disclaimer);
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

        AppendCollapsibleNotice(sb, normalized, isTrainer: false, SafetyDisclaimers.GetClinicalDisclaimer(normalized, confirmedPediatric));
        return sb.ToString().TrimEnd();
    }

    public static string FormatTrainerTurnMarkdown(
        PatientProfile patient,
        ExactClinicalAge age,
        PersonalTrainerTurnResultDto result,
        IReadOnlyList<SpecialistConsultationRecord>? consultations,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        string personaTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(SpecialistPersonaKind.PersonalTrainer, normalized);
        StringBuilder sb = new();

        sb.AppendLine(CultureInfo.InvariantCulture, $"### {personaTitle} — {patient.DisplayName}");

        if (result.ExertionalRedFlags.IsTriggered || result.VerifiedRoutineProposal?.ExertionalRedFlagStopTriggered == true)
        {
            string stopBanner = result.VerifiedRoutineProposal?.ExertionalRedFlagEscalationMessage
                ?? SafetyDisclaimers.GetExertionalStopBanner(normalized, result.ExertionalRedFlags.TriggerCodes);
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"> **{stopBanner}**");
            AppendCollapsibleNotice(sb, normalized, isTrainer: true, SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, confirmedPediatric));
            return sb.ToString().TrimEnd();
        }

        if (!string.IsNullOrWhiteSpace(result.CoachingMessageLocalized))
        {
            sb.AppendLine();
            sb.AppendLine(result.CoachingMessageLocalized);
        }

        if (result.VerifiedRoutineProposal is { WorkoutDays.Count: > 0 } proposal)
        {
            AppendRoutineMarkdownTables(sb, proposal);
        }

        AppendConsultationsDetailsBlock(sb, consultations, normalized);

        string disclaimer = string.IsNullOrWhiteSpace(result.DisclaimerText)
            ? SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, confirmedPediatric)
            : result.DisclaimerText;
        AppendCollapsibleNotice(sb, normalized, isTrainer: true, disclaimer);
        return sb.ToString().TrimEnd();
    }

    public static string FormatWorkoutConfirmationMarkdown(
        PatientProfile patient,
        ExactClinicalAge age,
        WorkoutLogSummaryDto logged,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        string personaTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(SpecialistPersonaKind.PersonalTrainer, normalized);
        StringBuilder sb = new();

        sb.AppendLine(CultureInfo.InvariantCulture, $"### {personaTitle} — {patient.DisplayName}");
        if (logged.LoggedSession.Sets.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("| Exercise | Reps | Load (kg) | Tonnage (kg) |");
            sb.AppendLine("| --- | ---: | ---: | ---: |");
            foreach (WorkoutSetRecordDto set in logged.LoggedSession.Sets.Take(12))
            {
                string load = set.LoadKg is decimal kg ? kg.ToString("0.0", CultureInfo.InvariantCulture) : "-";
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {EscapeMarkdownCell(set.ExerciseDisplayName)} | {set.Reps} | {load} | {set.TonnageKg:0.0} |");
            }
        }

        if (!string.IsNullOrWhiteSpace(logged.LocalizedSummaryMessage))
        {
            sb.AppendLine();
            sb.AppendLine(logged.LocalizedSummaryMessage);
        }

        string disclaimer = string.IsNullOrWhiteSpace(logged.DisclaimerText)
            ? SafetyDisclaimers.GetPersonalTrainerDisclaimer(normalized, confirmedPediatric)
            : logged.DisclaimerText;
        AppendCollapsibleNotice(sb, normalized, isTrainer: true, disclaimer);
        return sb.ToString().TrimEnd();
    }

    public static (string Markdown, IReadOnlyList<IReadOnlyList<BotInlineButton>> Keyboard) BuildTopicsHubCard(
        string coordinatorBotUsername,
        PatientProfile selfProfile,
        IReadOnlyList<TopicPatientRouteRecord> routes,
        IReadOnlyList<ManagedSpecialistBotRecord> managedBots,
        bool canManageBots,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string cleanBotUser = coordinatorBotUsername.Trim().TrimStart('@');
        StringBuilder sb = new();

        sb.AppendLine(normalized switch
        {
            LanguageMirroringService.RussianLocale => $"### Панель специалистов — {selfProfile.DisplayName}",
            LanguageMirroringService.CzechLocale => $"### Přehled specialistů — {selfProfile.DisplayName}",
            _ => $"### Care Team Workspace — {selfProfile.DisplayName}",
        });
        sb.AppendLine();
        sb.AppendLine(normalized switch
        {
            LanguageMirroringService.RussianLocale => "Каждая специализация ведётся в отдельной теме этого чата. Локальные специалисты могут консультироваться друг с другом по вашей карте (команда /consult).",
            LanguageMirroringService.CzechLocale => "Každá specializace má vlastní vlákno v tomto chatu. Lokální specialisté spolu mohou konzultovat v rámci vaší dokumentace (příkaz /consult).",
            _ => "Each specialist runs in its own dedicated topic in this chat. Local specialists collaborate in-process over your encrypted record (or via /consult).",
        });
        sb.AppendLine();

        List<IReadOnlyList<BotInlineButton>> buttons = [];
        foreach (SpecialistPersonaDescriptor persona in SpecialistPersonaRegistry.DefaultSelfPersonas)
        {
            AppendTopicsHubPersonaEntry(sb, buttons, cleanBotUser, selfProfile.PatientId, persona, routes, managedBots, normalized);
        }

        sb.AppendLine();
        sb.AppendLine(normalized switch
        {
            LanguageMirroringService.RussianLocale => "Профильные узкие специалисты (например, Диабетолог) подключаются автоматически по направлению Терапевта или вашему запросу в обычном сообщении.",
            LanguageMirroringService.CzechLocale => "Další úzce zaměření specialisté (například Diabetolog) se otevírají automaticky na doporučení Praktického lékaře nebo na vaši žádost v běžné zprávě.",
            _ => "Additional subspecialists (such as Diabetologist) are provisioned automatically when referred by your General Physician or requested in conversation.",
        });

        if (canManageBots && !string.IsNullOrWhiteSpace(cleanBotUser))
        {
            sb.AppendLine();
            sb.AppendLine(normalized switch
            {
                LanguageMirroringService.RussianLocale => "Отправьте /agents, чтобы при желании создать отдельных управляемых Telegram-ботов для каждого специалиста.",
                LanguageMirroringService.CzechLocale => "Odešlete /agents pro vytvoření samostatných spravovaných Telegram botů pro jednotlivé specialisty.",
                _ => "Send /agents to spin up optional dedicated Managed Telegram Bots for individual specialists.",
            });
        }

        return (sb.ToString().TrimEnd(), buttons);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal hub card entry formatter.")]
    private static void AppendTopicsHubPersonaEntry(
        StringBuilder sb,
        List<IReadOnlyList<BotInlineButton>> buttons,
        string cleanBotUser,
        Guid selfPatientId,
        SpecialistPersonaDescriptor persona,
        IReadOnlyList<TopicPatientRouteRecord> routes,
        IReadOnlyList<ManagedSpecialistBotRecord> managedBots,
        string normalizedLocale)
    {
        TopicPatientRouteRecord? activeTopic = routes.FirstOrDefault(
            r => r.PatientId == selfPatientId
                 && r.TopicPurpose == persona.Purpose
                 && r.RouteStatus == TopicRouteStatus.Active
                 && r.MessageThreadId > 0);
        ManagedSpecialistBotRecord? managedBot = managedBots.FirstOrDefault(
            b => b.IsActive && b.PersonaKind == persona.PersonaKind);

        string title = SpecialistPersonaPromptCatalog.GetDisplayTitle(persona.PersonaKind, normalizedLocale);
        if (activeTopic is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **{title}** — Topic #{activeTopic.MessageThreadId}");
            if (!string.IsNullOrWhiteSpace(cleanBotUser))
            {
                buttons.Add([BotInlineButton.FromUrl($"Open {title}", $"https://t.me/{cleanBotUser}/{activeTopic.MessageThreadId}")]);
            }
        }

        if (managedBot is not null)
        {
            buttons.Add([BotInlineButton.FromUrl($"Open @{managedBot.BotUsername}", $"https://t.me/{managedBot.BotUsername}")]);
        }
    }

    public static (string Markdown, IReadOnlyList<IReadOnlyList<BotInlineButton>> Keyboard) BuildManagedAgentsCard(
        string coordinatorBotUsername,
        PatientProfile selfProfile,
        IReadOnlyList<ManagedSpecialistBotRecord> managedBots,
        bool canManageBots,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string cleanManager = coordinatorBotUsername.Trim().TrimStart('@');
        StringBuilder sb = new();

        sb.AppendLine(normalized switch
        {
            LanguageMirroringService.RussianLocale => $"### Управляемые боты специалистов — {selfProfile.DisplayName}",
            LanguageMirroringService.CzechLocale => $"### Spravovaní boti specialistů — {selfProfile.DisplayName}",
            _ => $"### Managed Specialist Bots — {selfProfile.DisplayName}",
        });
        sb.AppendLine();

        if (!canManageBots)
        {
            sb.AppendLine(normalized switch
            {
                LanguageMirroringService.RussianLocale =>
                    "Для создания отдельных ботов специалистов включите **Bot Management Mode** для этого бота в @BotFather Mini App. Сейчас все специалисты доступны в отдельных темах (/topics) и консультируются друг с другом локально.",
                LanguageMirroringService.CzechLocale =>
                    "Pro vytvoření samostatných botů specialistů zapněte **Bot Management Mode** v @BotFather Mini App. Všichni specialisté jsou již nyní dostupní ve vlastních vláknech (/topics) a konzultují spolu lokálně.",
                _ =>
                    "Enable **Bot Management Mode** for this bot in the @BotFather Mini App to create dedicated standalone bots per specialist. All specialists are already available as private-chat topics (/topics) and collaborate locally.",
            });
            return (sb.ToString().TrimEnd(), []);
        }

        List<IReadOnlyList<BotInlineButton>> rows = [];
        string userPrefix = BuildSafeBotUsernamePrefix(cleanManager);
        foreach (SpecialistPersonaDescriptor persona in SpecialistPersonaRegistry.DefaultSelfPersonas)
        {
            string title = SpecialistPersonaPromptCatalog.GetDisplayTitle(persona.PersonaKind, normalized);
            ManagedSpecialistBotRecord? existing = managedBots.FirstOrDefault(
                b => b.IsActive && b.PersonaKind == persona.PersonaKind);

            if (existing is not null)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- **{title}** — active (@{existing.BotUsername})");
                rows.Add([BotInlineButton.FromUrl($"Open {title} (@{existing.BotUsername})", $"https://t.me/{existing.BotUsername}")]);
            }
            else
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- **{title}** — not created yet");
                string suggestedUsername = $"{userPrefix}_{persona.BotUsernameSuffix}";
                string encodedName = Uri.EscapeDataString(persona.DefaultBotDisplayName);
                string newBotUrl = $"https://t.me/newbot/{cleanManager}/{suggestedUsername}?name={encodedName}";
                rows.Add([BotInlineButton.FromUrl($"Create {persona.DefaultBotDisplayName} Bot", newBotUrl)]);
            }
        }

        return (sb.ToString().TrimEnd(), rows);
    }

    public static IReadOnlyList<BotMenuCommand> BuildMenuCommands(string locale, bool isDedicatedSpecialistBot)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        return isDedicatedSpecialistBot
            ? BuildSpecialistBotMenuCommands(normalized)
            : BuildCoordinatorMenuCommands(normalized);
    }

    private static IReadOnlyList<BotMenuCommand> BuildSpecialistBotMenuCommands(string normalized) =>
        normalized switch
        {
            LanguageMirroringService.RussianLocale =>
            [
                new("consult", "Консультация со смежным локальным специалистом"),
                new("chart", "Построить график динамики показателя или прогресса"),
                new("whoami", "Показать активный профиль и специализацию"),
                new("cancel", "Отменить активный запрос"),
                new("help", "Справка по работе со специалистом"),
            ],
            LanguageMirroringService.CzechLocale =>
            [
                new("consult", "Konzultace s dalším lokálním specialistou"),
                new("chart", "Vykreslit graf vývoje hodnot nebo tréninku"),
                new("whoami", "Zobrazit aktivní profil a specializaci"),
                new("cancel", "Zrušit probíhající akci"),
                new("help", "Nápověda ke specialistovi"),
            ],
            _ =>
            [
                new("consult", "Consult another local specialist persona"),
                new("chart", "Render biomarker or training progression chart"),
                new("whoami", "Show active patient profile and persona"),
                new("cancel", "Cancel active prompt"),
                new("help", "Show specialist capabilities"),
            ],
        };

    private static IReadOnlyList<BotMenuCommand> BuildCoordinatorMenuCommands(string normalized) =>
        normalized switch
        {
            LanguageMirroringService.RussianLocale =>
            [
                new("topics", "Открыть панель тем специалистов"),
                new("agents", "Управляемые боты специалистов"),
                new("consult", "Совместная консультация локальных специалистов"),
                new("patients", "Профили членов семьи"),
                new("chart", "График динамики лабораторного показателя"),
                new("whoami", "Текущий профиль и тема"),
                new("cancel", "Отменить активное действие"),
                new("help", "Справка"),
            ],
            LanguageMirroringService.CzechLocale =>
            [
                new("topics", "Otevřít přehled vláken specialistů"),
                new("agents", "Spravovaní boti specialistů"),
                new("consult", "Konzultace mezi lokálními specialisty"),
                new("patients", "Profily členů domácnosti"),
                new("chart", "Graf vývoje laboratorního ukazatele"),
                new("whoami", "Aktivní profil a vlákno"),
                new("cancel", "Zrušit probíhající akci"),
                new("help", "Nápověda"),
            ],
            _ =>
            [
                new("topics", "Open care team topics workspace"),
                new("agents", "Create or open managed specialist bots"),
                new("consult", "Consult another local specialist persona"),
                new("patients", "List household patient profiles"),
                new("chart", "Render longitudinal biomarker chart"),
                new("whoami", "Show active patient profile and topic"),
                new("cancel", "Cancel active prompt"),
                new("help", "Show help and available specialists"),
            ],
        };

    private static void AppendContextMetaLine(
        StringBuilder sb,
        PatientProfile patient,
        ExactClinicalAge age,
        bool confirmedPediatric,
        string normalizedLocale)
    {
        if (!patient.IsDemographicsConfirmed)
        {
            return;
        }

        string pedSuffix = confirmedPediatric ? $" | {SafetyDisclaimers.GetPediatricBadge(normalizedLocale)}" : string.Empty;
        sb.AppendLine(CultureInfo.InvariantCulture, $"*{patient.Relationship} | {age.Years}y | {patient.SexAtBirth}{pedSuffix}*");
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

    private static void AppendRoutineMarkdownTables(StringBuilder sb, TrainingRoutineProposalDto proposal)
    {
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"#### {proposal.Title} ({proposal.AnalyzedSessionCount} diary sessions reviewed)");
        foreach (string constraintNote in proposal.AppliedMedicalConstraintNotes)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {constraintNote}");
        }

        foreach (PrescribedWorkoutDayDto day in proposal.WorkoutDays)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"**{day.DayTitleLocalized}**");
            sb.AppendLine("| Exercise | Sets x Reps | Load | RPE |");
            sb.AppendLine("| --- | --- | ---: | ---: |");
            foreach (PrescribedExerciseDto ex in day.Exercises)
            {
                string load = ex.TargetLoadKg is decimal kg ? string.Create(CultureInfo.InvariantCulture, $"{kg:0.0} kg") : "-";
                string rpe = ex.TargetRpe is decimal r ? r.ToString("0.0", CultureInfo.InvariantCulture) : "-";
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"| {EscapeMarkdownCell(ex.LocalizedDisplayName)} | {ex.Sets} x {ex.TargetRepsMin}-{ex.TargetRepsMax} | {load} | {rpe} |");
            }
        }
    }

    private static void AppendConsultationsDetailsBlock(
        StringBuilder sb,
        IReadOnlyList<SpecialistConsultationRecord>? consultations,
        string normalizedLocale)
    {
        if (consultations is null || consultations.Count == 0)
        {
            return;
        }

        string consultedNames = string.Join(
            ", ",
            consultations
                .Select(c => SpecialistPersonaPromptCatalog.GetDisplayTitle(c.TargetPersona, normalizedLocale))
                .Distinct(StringComparer.Ordinal));

        string summaryHeading = normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => $"Консультации локальных специалистов ({consultedNames})",
            LanguageMirroringService.CzechLocale => $"Konzultace lokálních specialistů ({consultedNames})",
            _ => $"Local Specialist Consultations ({consultedNames})",
        };

        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"<details><summary>{summaryHeading}</summary>");
        sb.AppendLine();
        foreach (SpecialistConsultationRecord item in consultations)
        {
            string targetTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(item.TargetPersona, normalizedLocale);
            sb.AppendLine(CultureInfo.InvariantCulture, $"**{targetTitle}**");
            sb.AppendLine(item.VerifiedSummary);
            sb.AppendLine();
        }

        sb.AppendLine("</details>");
    }

    private static void AppendSpecialistReferralsSection(
        StringBuilder sb,
        IReadOnlyList<SpecialistReferralDto>? referrals,
        IReadOnlyList<string> clarifyingQuestions,
        IReadOnlyDictionary<string, int>? routedInstalledReferralThreads,
        string normalizedLocale)
    {
        if (referrals is null || referrals.Count == 0)
        {
            return;
        }

        foreach (SpecialistReferralDto referral in referrals)
        {
            string code = SpecialistPersonaPromptCatalog.NormalizeRequestedSpecialtyCode(referral.RequestedSpecialtyCode);
            if (SpecialistPersonaRegistry.TryResolveInstalledSpecialist(code, out SpecialistPersonaDescriptor? installed) && installed is not null)
            {
                AppendInstalledSpecialistReferralNotice(sb, installed.PersonaKind, referral, routedInstalledReferralThreads, code, normalizedLocale);
            }
            else
            {
                AppendUninstalledSpecialistReferralNotice(sb, code, referral, clarifyingQuestions, normalizedLocale);
            }
        }
    }

    private static void AppendInstalledSpecialistReferralNotice(
        StringBuilder sb,
        SpecialistPersonaKind targetPersona,
        SpecialistReferralDto referral,
        IReadOnlyDictionary<string, int>? routedThreads,
        string code,
        string normalizedLocale)
    {
        string targetTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(targetPersona, normalizedLocale);
        string threadSuffix = routedThreads is not null && routedThreads.TryGetValue(code, out int tid) && tid > 0
            ? string.Create(CultureInfo.InvariantCulture, $" (#{tid})")
            : string.Empty;

        sb.AppendLine();
        string line = normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale =>
                $"**Направление к профильному специалисту:** открыта тема **{targetTitle}**{threadSuffix} — {referral.ReferralReasonLocalized}",
            LanguageMirroringService.CzechLocale =>
                $"**Doporučení ke specialistovi:** otevřeno vlákno **{targetTitle}**{threadSuffix} — {referral.ReferralReasonLocalized}",
            _ =>
                $"**Specialist Referral Initiated:** routed to **{targetTitle}** topic{threadSuffix} — {referral.ReferralReasonLocalized}",
        };
        sb.AppendLine(line);
    }

    private static void AppendUninstalledSpecialistReferralNotice(
        StringBuilder sb,
        string code,
        SpecialistReferralDto referral,
        IReadOnlyList<string> clarifyingQuestions,
        string normalizedLocale)
    {
        string specialtyName = BotLocalizedTextCatalog.FormatUninstalledSpecialtyDisplayName(code, normalizedLocale);
        sb.AppendLine();
        string notice = normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale =>
                $"**Рекомендована консультация профильного врача ({specialtyName}):** {referral.ReferralReasonLocalized}\n" +
                $"- Отдельный цифровой специалист **{specialtyName}** пока **не установлен в приложении**; пожалуйста, обратитесь к профильному врачу ({specialtyName}) очно.",
            LanguageMirroringService.CzechLocale =>
                $"**Doporučeno vyšetření u specialisty ({specialtyName}):** {referral.ReferralReasonLocalized}\n" +
                $"- Samostatný digitální specialista **{specialtyName}** zatím **není v aplikaci nainstalován**; objednejte se prosím na osobní vyšetření ({specialtyName}).",
            _ =>
                $"**Specialist Evaluation Recommended ({specialtyName}):** {referral.ReferralReasonLocalized}\n" +
                $"- A dedicated **{specialtyName}** specialist agent is **not yet installed in the app**; please schedule an in-person consultation with a licensed **{specialtyName}**.",
        };
        sb.AppendLine(notice);

        AppendInPersonQuestionsForUninstalledSpecialty(sb, specialtyName, clarifyingQuestions, normalizedLocale);
    }

    private static void AppendInPersonQuestionsForUninstalledSpecialty(
        StringBuilder sb,
        string specialtyName,
        IReadOnlyList<string> clarifyingQuestions,
        string normalizedLocale)
    {
        string qHeading = normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => $"**Вопросы для очного приёма ({specialtyName})**",
            LanguageMirroringService.CzechLocale => $"**Otázky na osobní vyšetření ({specialtyName})**",
            _ => $"**Questions to Bring to an In-Person {specialtyName}**",
        };
        sb.AppendLine(qHeading);

        if (clarifyingQuestions.Count > 0)
        {
            foreach (string q in clarifyingQuestions.Take(3))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {q}");
            }

            return;
        }

        string defaultQuestion = normalizedLocale switch
        {
            LanguageMirroringService.RussianLocale => "Какие дополнительные обследования, целевые показатели и корректировки терапии показаны с учётом этих данных?",
            LanguageMirroringService.CzechLocale => "Jaká doplňující vyšetření, cílové hodnoty a úpravy léčby jsou na základě těchto nálezů indikovány?",
            _ => "Which confirmatory diagnostic workup, target thresholds, and treatment adjustments are indicated based on these findings?",
        };
        sb.AppendLine(CultureInfo.InvariantCulture, $"- {defaultQuestion}");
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
        bool isTrainer,
        string disclaimer)
    {
        string summaryLabel = (normalizedLocale, isTrainer) switch
        {
            (LanguageMirroringService.RussianLocale, true) => "Безопасность тренировок",
            (LanguageMirroringService.RussianLocale, false) => "Клиническое уведомление",
            (LanguageMirroringService.CzechLocale, true) => "Bezpečnostní upozornění",
            (LanguageMirroringService.CzechLocale, false) => "Klinické upozornění",
            (LanguageMirroringService.UkrainianLocale, true) => "Безпека тренувань",
            (LanguageMirroringService.UkrainianLocale, false) => "Клінічне повідомлення",
            (LanguageMirroringService.GermanLocale, true) => "Trainingssicherheitshinweis",
            (LanguageMirroringService.GermanLocale, false) => "Klinischer Hinweis",
            (LanguageMirroringService.SpanishLocale, true) => "Aviso de seguridad deportiva",
            (LanguageMirroringService.SpanishLocale, false) => "Aviso clínico",
            (LanguageMirroringService.FrenchLocale, true) => "Avis de sécurité sportive",
            (LanguageMirroringService.FrenchLocale, false) => "Avis clinique",
            (LanguageMirroringService.PolishLocale, true) => "Bezpieczeństwo treningu",
            (LanguageMirroringService.PolishLocale, false) => "Informacja kliniczna",
            (LanguageMirroringService.ItalianLocale, true) => "Sicurezza dell'allenamento",
            (LanguageMirroringService.ItalianLocale, false) => "Avviso clinico",
            (LanguageMirroringService.PortugueseLocale, true) => "Segurança do treino",
            (LanguageMirroringService.PortugueseLocale, false) => "Aviso clínico",
            (_, true) => "Training Safety Notice",
            _ => "Clinical Notice",
        };

        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"<details><summary>{summaryLabel}</summary>");
        sb.AppendLine();
        sb.AppendLine(disclaimer);
        sb.AppendLine("</details>");
    }

    private static string BuildSafeBotUsernamePrefix(string coordinatorUsername)
    {
        string baseName = coordinatorUsername.EndsWith("_bot", StringComparison.OrdinalIgnoreCase)
            ? coordinatorUsername[..^4]
            : coordinatorUsername;
        string cleaned = new(baseName.Where(static c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = "aimed";
        }

        return cleaned.Length > 14 ? cleaned[..14] : cleaned;
    }

    private static string EscapeMarkdownCell(string text) =>
        text.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
}
