using System.Globalization;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Localization;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Deterministic EN/RU/CS localized plain-text catalog for <c>AiMedical.Bot.Host</c> enforcing same-language mirroring (ADR-005)
/// and strict zero-emoji physician-grade tone (ADR-012).
/// </summary>
internal static class BotLocalizedTextCatalog
{
    public static string CancelButton(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Отмена",
            LanguageMirroringService.CzechLocale => "Zrušit",
            _ => "Cancel",
        };

    public static string InvalidBirthDateMessage(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "Укажите корректную дату рождения в формате YYYY-MM-DD (не в будущем и не старше 125 лет).",
            LanguageMirroringService.CzechLocale =>
                "Zadejte platné datum narození ve formátu YYYY-MM-DD (nikoli v budoucnosti a nejvýše 125 let).",
            _ =>
                "Please enter a valid Date of Birth in YYYY-MM-DD format (not in the future and within 125 years).",
        };

    public static string DependantSexAtBirthPrompt(string locale, DateOnly dob)
    {
        string formattedDob = dob.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                $"Дата рождения: {formattedDob}\nУкажите биологический пол при рождении (используется для лабораторных референсных интервалов и расчёта СКФ):",
            LanguageMirroringService.CzechLocale =>
                $"Datum narození: {formattedDob}\nVyberte biologické pohlaví při narození (pro laboratorní referenční meze a výpočet eGFR):",
            _ =>
                $"Date of Birth: {formattedDob}\nSelect biological sex recorded at birth (used for laboratory reference intervals and eGFR equations):",
        };
    }

    public static (string Female, string Male, string Intersex) SexButtonLabels(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => ("Женский (Female)", "Мужской (Male)", "Интерсекс (Intersex)"),
            LanguageMirroringService.CzechLocale => ("Žena (Female)", "Muž (Male)", "Intersex"),
            _ => ("Female", "Male", "Intersex"),
        };

    public static string OnboardingCompletedMessage(
        string locale,
        PatientProfile selfProfile,
        ExactClinicalAge age,
        int generalistThreadId = 0)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool isPediatric = selfProfile.IsDemographicsConfirmed && age.IsPediatric;
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(normalized, isPediatric);
        string threadText = generalistThreadId.ToString(CultureInfo.InvariantCulture);

        return normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"General Physician — {selfProfile.DisplayName} (тема #{threadText}).\n\n" +
                "Отправьте медицинский документ (PDF или снимок лабораторного отчёта, выписки или заключения) либо задайте клинический вопрос в свободной форме. " +
                "Дата рождения и базовый анамнез определяются автоматически из загруженных отчётов или уточняются в диалоге.\n\n" +
                "Рекомендация по приватности Telegram: включите автоудаление сообщений (24 ч - 7 дней), отключите предпросмотр уведомлений на экране блокировки и автосохранение в галерею.\n\n" +
                $"Задавайте вопросы и описывайте цели обычными сообщениями; если мне понадобится уточнение или подтверждение, я спрошу.\n\n{disclaimer}",
            LanguageMirroringService.CzechLocale =>
                $"General Physician — {selfProfile.DisplayName} (vlákno #{threadText}).\n\n" +
                "Nahrajte klinický dokument (PDF nebo snímek laboratorního nálezu či lékařské zprávy) nebo napište svůj dotaz. " +
                "Datum narození a základní anamnéza se doplní automaticky z nahrané zprávy nebo přirozeně v rozhovoru.\n\n" +
                "Doporučení pro soukromí v Telegramu: zapněte automatické mazání zpráv (24 h - 7 dní), vypněte náhledy oznámení na zamčené obrazovce a ukládání do galerie.\n\n" +
                $"Pište své otázky a cíle běžnými zprávami; pokud budu potřebovat upřesnění nebo potvrzení, zeptám se.\n\n{disclaimer}",
            _ =>
                $"General Physician — {selfProfile.DisplayName} (thread #{threadText}).\n\n" +
                "Upload a clinical PDF or image (laboratory report, specialist note, or diagnostic summary) or ask a clinical question directly. " +
                "Your date of birth and baseline history will be populated automatically from uploaded reports or noted naturally during conversation.\n\n" +
                "Telegram privacy note: consider enabling a 24h-7d chat auto-delete timer, disabling lock-screen message previews, and turning off save-to-gallery.\n\n" +
                $"Describe what you need in ordinary messages; I will ask if clarification or confirmation is needed.\n\n{disclaimer}",
        };
    }

    public static string SpecialistTopicsReadyMessage(
        string locale,
        IReadOnlyList<(string Title, int ThreadId)> topics)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string header = normalized switch
        {
            LanguageMirroringService.RussianLocale => "Выделенные темы специалистов готовы:",
            LanguageMirroringService.CzechLocale => "Vyhrazená vlákna specialistů jsou připravena:",
            _ => "Dedicated specialist threads are ready:",
        };
        string footer = normalized switch
        {
            LanguageMirroringService.RussianLocale => "Напишите вопрос, расскажите о тренировочной цели или загрузите документ прямо здесь. Если понадобится, я сам направлю запрос нужному специалисту.",
            LanguageMirroringService.CzechLocale => "Napište dotaz, popište svůj tréninkový cíl nebo sem nahrajte dokument. Pokud bude třeba, předám požadavek správnému specialistovi.",
            _ => "Ask a clinical question, describe a training goal, or upload a document here. I will route your request to the right specialist when needed.",
        };

        return FormatTopicDirectoryMessage(header, topics, footer);
    }

    private static string FormatTopicDirectoryMessage(
        string header,
        IReadOnlyList<(string Title, int ThreadId)> topics,
        string footer)
    {
        StringBuilder sb = new();
        sb.AppendLine(header);
        foreach ((string title, int threadId) in topics)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {title} (#{threadId})");
        }

        sb.AppendLine();
        sb.Append(footer);
        return sb.ToString();
    }

    public static string FormatPatientContextHeader(
        string locale,
        PatientProfile patient,
        ExactClinicalAge age,
        TopicPurpose purpose)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;

        if (purpose == TopicPurpose.PersonalTrainer)
        {
            string modeNote = confirmedPediatric ? $" | {SafetyDisclaimers.GetPediatricBadge(normalized)}" : string.Empty;
            return normalized switch
            {
                LanguageMirroringService.RussianLocale => $"{patient.DisplayName} — Персональный тренер (медицинский контекст чтения активен{modeNote})",
                LanguageMirroringService.CzechLocale => $"{patient.DisplayName} — Osobní trenér (lékařský bezpečnostní kontext aktivní{modeNote})",
                _ => $"{patient.DisplayName} — Personal Trainer (Read-Only Medical Context Active{modeNote})",
            };
        }

        if (!patient.IsDemographicsConfirmed)
        {
            return normalized switch
            {
                LanguageMirroringService.RussianLocale => $"{patient.DisplayName} — Терапевт ({patient.Relationship})",
                LanguageMirroringService.CzechLocale => $"{patient.DisplayName} — Praktický lékař ({patient.Relationship})",
                _ => $"{patient.DisplayName} — General Physician ({patient.Relationship})",
            };
        }

        string pedBadge = confirmedPediatric ? $" | {SafetyDisclaimers.GetPediatricBadge(normalized)}" : string.Empty;
        return $"{patient.DisplayName} ({patient.Relationship}, {age.Years}y, {patient.SexAtBirth}{pedBadge})";
    }

    public static string FormatGeneralistTopicTitle(string displayName) =>
        string.IsNullOrWhiteSpace(displayName)
            ? "General Physician"
            : $"General Physician — {displayName.Trim()}";

    public static string FormatDependantTopicTitle(string displayName, bool isPediatric)
    {
        string cleanName = string.IsNullOrWhiteSpace(displayName) ? "Dependant" : displayName.Trim();
        return isPediatric
            ? $"{cleanName} (Pediatrics)"
            : $"General Physician — {cleanName}";
    }

    public static string FormatTrainerTopicTitle(string displayName) =>
        string.IsNullOrWhiteSpace(displayName)
            ? "Personal Trainer"
            : $"Personal Trainer — {displayName.Trim()}";

    public static string FormatNutritionistTopicTitle(string displayName, string locale = LanguageMirroringService.EnglishLocale)
    {
        string prefix = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Нутрициолог",
            LanguageMirroringService.CzechLocale => "Nutriční specialista",
            _ => "Nutritionist",
        };
        return string.IsNullOrWhiteSpace(displayName)
            ? prefix
            : $"{prefix} — {displayName.Trim()}";
    }

    public static string FormatDiabetologistTopicTitle(string displayName, string locale = LanguageMirroringService.EnglishLocale)
    {
        string prefix = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Диабетолог",
            LanguageMirroringService.CzechLocale => "Diabetolog",
            _ => "Diabetologist",
        };
        return string.IsNullOrWhiteSpace(displayName)
            ? prefix
            : $"{prefix} — {displayName.Trim()}";
    }

    public static string FormatUninstalledSpecialtyDisplayName(string requestedSpecialtyCode, string locale)
    {
        string normLocale = LanguageMirroringService.NormalizeLocale(locale);
        string code = AiMedical.Harness.Abstractions.SpecialistPersonaPromptCatalog.NormalizeRequestedSpecialtyCode(requestedSpecialtyCode);
        return (normLocale, code) switch
        {
            (LanguageMirroringService.RussianLocale, "cardiologist") => "Кардиолог (Cardiologist)",
            (LanguageMirroringService.RussianLocale, "nephrologist") => "Нефролог (Nephrologist)",
            (LanguageMirroringService.RussianLocale, "gastroenterologist") => "Гастроэнтеролог (Gastroenterologist)",
            (LanguageMirroringService.RussianLocale, "dermatologist") => "Дерматолог (Dermatologist)",
            (LanguageMirroringService.RussianLocale, "hematologist") => "Гематолог (Hematologist)",
            (LanguageMirroringService.RussianLocale, "endocrinologist") => "Эндокринолог (Endocrinologist)",
            (LanguageMirroringService.RussianLocale, "neurologist") => "Невролог (Neurologist)",
            (LanguageMirroringService.RussianLocale, "rheumatologist") => "Ревматолог (Rheumatologist)",
            (LanguageMirroringService.RussianLocale, "pulmonologist") => "Пульмонолог (Pulmonologist)",
            (LanguageMirroringService.CzechLocale, "cardiologist") => "Kardiolog (Cardiologist)",
            (LanguageMirroringService.CzechLocale, "nephrologist") => "Nefrolog (Nephrologist)",
            (LanguageMirroringService.CzechLocale, "gastroenterologist") => "Gastroenterolog (Gastroenterologist)",
            (LanguageMirroringService.CzechLocale, "dermatologist") => "Dermatolog (Dermatologist)",
            (LanguageMirroringService.CzechLocale, "hematologist") => "Hematolog (Hematologist)",
            (LanguageMirroringService.CzechLocale, "endocrinologist") => "Endokrinolog (Endocrinologist)",
            (LanguageMirroringService.CzechLocale, "neurologist") => "Neurolog (Neurologist)",
            (LanguageMirroringService.CzechLocale, "rheumatologist") => "Revmatolog (Rheumatologist)",
            (LanguageMirroringService.CzechLocale, "pulmonologist") => "Pneumolog (Pulmonologist)",
            (_, "cardiologist") => "Cardiologist",
            (_, "nephrologist") => "Nephrologist",
            (_, "gastroenterologist") => "Gastroenterologist",
            (_, "dermatologist") => "Dermatologist",
            (_, "hematologist") => "Hematologist",
            (_, "endocrinologist") => "Endocrinologist",
            (_, "neurologist") => "Neurologist",
            (_, "rheumatologist") => "Rheumatologist",
            (_, "pulmonologist") => "Pulmonologist",
            _ => FormatFallbackSpecialtyLabel(code),
        };
    }

    private static string FormatFallbackSpecialtyLabel(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Specialist";
        }

        string[] parts = code.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts.Select(static p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    public static string FormatSpecialistTopicPointerReply(string topicTitle, int threadId, string locale)
    {
        string num = threadId.ToString(CultureInfo.InvariantCulture);
        return LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => $"Профильная тема специалиста активна: \"{topicTitle}\" (#{num}).",
            LanguageMirroringService.CzechLocale => $"Vlákno specialisty je aktivní: \"{topicTitle}\" (#{num}).",
            _ => $"Dedicated specialist thread ready: \"{topicTitle}\" (#{num}).",
        };
    }

    public static string FormatSpecialistReferralHandoffMarkdown(
        SpecialistPersonaKind targetPersona,
        PatientProfile patient,
        SpecialistReferralDto referral,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string targetTitle = AiMedical.Harness.Abstractions.SpecialistPersonaPromptCatalog.GetDisplayTitle(targetPersona, normalized);
        string refsLine = referral.CitedProvenanceOrObservationIds.Count > 0
            ? string.Join(", ", referral.CitedProvenanceOrObservationIds.Take(6))
            : "-";

        return normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"### Направление от Терапевта -> {targetTitle} ({patient.DisplayName})\n\n" +
                $"- **Причина направления:** {referral.ReferralReasonLocalized}\n" +
                $"- **Клиническая сводка передачи:** {referral.ClinicalHandoffSummary}\n" +
                $"- **Связанные записи:** `{refsLine}`",
            LanguageMirroringService.CzechLocale =>
                $"### Předání od Praktického lékaře -> {targetTitle} ({patient.DisplayName})\n\n" +
                $"- **Důvod předání:** {referral.ReferralReasonLocalized}\n" +
                $"- **Klinické shrnutí:** {referral.ClinicalHandoffSummary}\n" +
                $"- **Podkladové záznamy:** `{refsLine}`",
            _ =>
                $"### General Physician Referral Handoff -> {targetTitle} ({patient.DisplayName})\n\n" +
                $"- **Referral Reason:** {referral.ReferralReasonLocalized}\n" +
                $"- **Clinical Handoff Summary:** {referral.ClinicalHandoffSummary}\n" +
                $"- **Grounded Record IDs:** `{refsLine}`",
        };
    }

    public static string UnmappedTopicBlockedMessage(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "Эта тема форума не привязана ни к одному профилю пациента. Автоматический возврат к основному профилю отключён во избежание смешения медицинских записей. Привяжите тему к существующему профилю или добавьте члена семьи:",
            LanguageMirroringService.CzechLocale =>
                "Toto téma fóra není přiřazeno žádnému profilu pacienta. Automatické přepnutí na hlavní profil je z bezpečnostních důvodů zablokováno. Přiřaďte téma k existujícímu pacientovi nebo přidejte člena rodiny:",
            _ =>
                "This Forum Topic is not bound to any patient profile. Automatic fallback to your primary profile is disabled to prevent cross-patient record mixing. Bind an existing family member or add a new profile:",
        };

    public static string TrainerTopicUploadRefusedMessage(
        string locale,
        string patientDisplayName,
        int? clinicalThreadId)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        int resolvedThread = clinicalThreadId ?? 0;
        bool isSelfGeneral = resolvedThread == 0;
        string threadText = resolvedThread.ToString(CultureInfo.InvariantCulture);

        return normalized switch
        {
            LanguageMirroringService.RussianLocale => isSelfGeneral
                ? $"Загрузка медицинских PDF и снимков в теме Персонального тренера запрещена (файл не скачан и не сохранён). Пожалуйста, отправьте медицинские документы для {patientDisplayName} в клинический чат (тема #0)."
                : $"Загрузка медицинских PDF и снимков в теме Персонального тренера запрещена (файл не скачан и не сохранён). Пожалуйста, отправьте медицинские документы в тему General Physician профиля {patientDisplayName} (тема #{threadText}).",
            LanguageMirroringService.CzechLocale => isSelfGeneral
                ? $"Nahrávání lékařských PDF a snímků v tématu Osobního trenéra je zablokováno (soubor nebyl stažen ani uložen). Nahrajte prosím klinické dokumenty pro {patientDisplayName} v klinickém chatu (vlákno #0)."
                : $"Nahrávání lékařských PDF a snímků v tématu Osobního trenéra je zablokováno (soubor nebyl stažen ani uložen). Nahrajte prosím klinické dokumenty v tématu General Physician pacienta {patientDisplayName} (vlákno #{threadText}).",
            _ => isSelfGeneral
                ? $"Clinical PDF and image uploads are blocked inside the Personal Trainer thread (no files downloaded or stored). Please upload clinical documents for {patientDisplayName} in the General Physician thread (#0)."
                : $"Clinical PDF and image uploads are blocked inside the Personal Trainer thread (no files downloaded or stored). Please upload clinical documents in {patientDisplayName}'s General Physician thread (#{threadText}).",
        };
    }

    public static string HardDobMismatchMessage(
        string locale,
        PatientProfile activePatient,
        DateOnly? extractedDob,
        string? extractedName,
        PatientProfile? matchedDependant)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string activeDobText = activePatient.DateOfBirth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string docDobText = extractedDob?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "unknown";
        string nameClause = string.IsNullOrWhiteSpace(extractedName) ? string.Empty : $" ({extractedName})";
        string matchHint = matchedDependant is null
            ? string.Empty
            : $" -> {matchedDependant.DisplayName}";

        return normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"Несовпадение даты рождения: дата рождения в документе ({docDobText}){nameClause} не совпадает с профилем активной темы {activePatient.DisplayName} ({activeDobText}). Импорт в активный профиль заблокирован{matchHint}. Выберите действие:",
            LanguageMirroringService.CzechLocale =>
                $"Neshoda data narození: datum narození v dokumentu ({docDobText}){nameClause} neodpovídá aktivnímu profilu {activePatient.DisplayName} ({activeDobText}). Import do aktivního pacienta je zablokován{matchHint}. Zvolte další postup:",
            _ =>
                $"Date of birth mismatch: document Date of Birth ({docDobText}){nameClause} conflicts with active patient {activePatient.DisplayName} ({activeDobText}). Import into the active profile is blocked{matchHint}. Select how to handle this upload:",
        };
    }

    public static string SoftQuarantineIdentityMessage(
        string locale,
        PatientProfile activePatient,
        DocumentIdentityBranch branch,
        string? extractedName)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        if (branch == DocumentIdentityBranch.SameDobUnrecognizedNameVariant)
        {
            return normalized switch
            {
                LanguageMirroringService.RussianLocale =>
                    $"Дата рождения совпадает с {activePatient.DisplayName}, но имя в документе (\"{extractedName ?? "-"}\") отличается. Подтвердить как вариант имени или отклонить загрузку?",
                LanguageMirroringService.CzechLocale =>
                    $"Datum narození souhlasí s {activePatient.DisplayName}, ale jméno v dokumentu (\"{extractedName ?? "-"}\") se liší. Potvrdit variantu jména nebo zahodit?",
                _ =>
                    $"Date of Birth matches {activePatient.DisplayName}, but the printed name ('{extractedName ?? "-"}') differs. Confirm name alias for {activePatient.DisplayName} or discard?",
            };
        }

        return normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"В заголовке документа отсутствует дата рождения. Подтвердите принадлежность профилю {activePatient.DisplayName}, направьте члену семьи или отклоните загрузку:",
            LanguageMirroringService.CzechLocale =>
                $"V záhlaví dokumentu chybí datum narození. Potvrďte, že patří pacientovi {activePatient.DisplayName}, přesměrujte jej nebo zahoďte:",
            _ =>
                $"Document header does not contain a Date of Birth. Confirm ownership for {activePatient.DisplayName}, route to a family member, or discard:",
        };
    }

    public static string TurnProcessingErrorMessage(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "Не удалось завершить обработку запроса из-за ошибки серверной или языковой службы. Повторите попытку через минуту или проверьте конфигурацию сервера командой 'aimed doctor'.",
            LanguageMirroringService.CzechLocale =>
                "Požadavek se nepodařilo dokončit kvůli chybě serverové nebo jazykové služby. Zkuste to prosím za chvíli znovu, případně ověřte konfiguraci serveru příkazem 'aimed doctor'.",
            _ =>
                "Your request could not be completed due to a backend or inference service error. Please try again shortly, or verify server configuration with 'aimed doctor'.",
        };

    public static string GoalDisplayLabel(string locale, TrainingGoalType goalType) =>
        (LanguageMirroringService.NormalizeLocale(locale), goalType) switch
        {
            (LanguageMirroringService.RussianLocale, TrainingGoalType.Hypertrophy) => "Гипертрофия",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.WeightGainHypertrophy) => "Набор массы и гипертрофия",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.Strength) => "Сила",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.FatLoss) => "Снижение жировой массы",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.BodyRecomposition) => "Рекомпозиция",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.Endurance) => "Выносливость",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.RehabMobility) => "Мобильность и ОФП",
            (LanguageMirroringService.RussianLocale, _) => "Общая физподготовка",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.Hypertrophy) => "Hypertrofie",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.WeightGainHypertrophy) => "Nabírání hmotnosti a hypertrofie",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.Strength) => "Síla",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.FatLoss) => "Redukce tuku",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.BodyRecomposition) => "Rekompozice",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.Endurance) => "Vytrvalost",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.RehabMobility) => "Mobilita a kompenzace",
            (LanguageMirroringService.CzechLocale, _) => "Všeobecná kondice",
            (_, TrainingGoalType.Hypertrophy) => "Hypertrophy",
            (_, TrainingGoalType.WeightGainHypertrophy) => "Weight Gain & Hypertrophy",
            (_, TrainingGoalType.Strength) => "Strength",
            (_, TrainingGoalType.FatLoss) => "Fat Loss",
            (_, TrainingGoalType.BodyRecomposition) => "Body Recomposition",
            (_, TrainingGoalType.Endurance) => "Endurance",
            (_, TrainingGoalType.RehabMobility) => "Rehab & Mobility",
            _ => "General Fitness",
        };
}
