using System.Globalization;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Localization;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Deterministic EN/RU/CS localized UI text catalog for <c>AiMedical.Bot.Host</c> ensuring 100% same-language mirroring (ADR-005).
/// </summary>
internal static class BotLocalizedTextCatalog
{
    public static string CancelButton(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "✖️ Отмена",
            LanguageMirroringService.CzechLocale => "✖️ Zrušit",
            _ => "✖️ Cancel",
        };

    public static string OnboardingPromptDob(string locale, string displayName) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                $"👋 Добро пожаловать, {displayName}!\nДля настройки вашего защищённого медицинского профиля введите дату рождения в формате YYYY-MM-DD (например, 1988-04-19).",
            LanguageMirroringService.CzechLocale =>
                $"👋 Vítejte, {displayName}!\nPro dokončení zabezpečeného zdravotního profilu zadejte prosím datum narození ve formátu YYYY-MM-DD (např. 1988-04-19).",
            _ =>
                $"👋 Welcome, {displayName}!\nTo set up your encrypted clinical profile, please reply with your Date of Birth in YYYY-MM-DD format (for example, 1988-04-19).",
        };

    public static string OnboardingInvalidDob(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "⚠️ Укажите корректную дату рождения в формате YYYY-MM-DD (не в будущем и не старше 125 лет).",
            LanguageMirroringService.CzechLocale =>
                "⚠️ Zadejte platné datum narození ve formátu YYYY-MM-DD (nikoli v budoucnosti a nejvýše 125 let).",
            _ =>
                "⚠️ Please enter a valid Date of Birth in YYYY-MM-DD format (not in the future and within 125 years).",
        };

    public static string OnboardingPromptSexAtBirth(string locale, DateOnly dob)
    {
        string formattedDob = dob.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                $"✓ Дата рождения: {formattedDob}\nВыберите биологический пол при рождении (используется для точных лабораторных референсных интервалов и расчёта СКФ):",
            LanguageMirroringService.CzechLocale =>
                $"✓ Datum narození: {formattedDob}\nVyberte biologické pohlaví při narození (pro přesné laboratorní referenční meze a výpočet eGFR):",
            _ =>
                $"✓ Date of Birth: {formattedDob}\nSelect biological sex recorded at birth (used for laboratory reference intervals and eGFR equations):",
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
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(normalized, age.IsPediatric);
        string threadText = generalistThreadId.ToString(CultureInfo.InvariantCulture);

        return normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"✅ Профиль активирован: 🩺 Терапевт (Generalist) — {selfProfile.DisplayName} ({age.Years} г. · тема #{threadText}).\n\n" +
                $"🔒 Напоминание о приватности Telegram: включите таймер автоудаления сообщений (24 ч – 7 дней), отключите предпросмотр уведомлений на экране блокировки и автосохранение в галерею.\n\n" +
                $"Команды: /whoami, /topics, /patients, /dependant add, /chart, /trainer start.\n\n{disclaimer}",
            LanguageMirroringService.CzechLocale =>
                $"✅ Profil aktivován: 🩺 Praktický lékař (Generalist) — {selfProfile.DisplayName} ({age.Years} let · vlákno #{threadText}).\n\n" +
                $"🔒 Doporučení pro soukromí v Telegramu: zapněte automatické mazání zpráv (24 h – 7 dní), vypněte náhledy oznámení na zamčené obrazovce a ukládání do galerie.\n\n" +
                $"Příkazy: /whoami, /topics, /patients, /dependant add, /chart, /trainer start.\n\n{disclaimer}",
            _ =>
                $"✅ Profile activated: 🩺 Generalist — {selfProfile.DisplayName} ({age.Years}y · topic #{threadText}).\n\n" +
                $"🔒 Telegram Privacy & Auto-Delete Reminder: enable a 24h–7d chat auto-delete timer, disable lock-screen message previews, and turn off save-to-gallery.\n\n" +
                $"Commands: /whoami, /topics, /patients, /dependant add, /chart, /trainer start.\n\n{disclaimer}",
        };
    }

    public static string SpecialistTopicsReadyMessage(
        string locale,
        IReadOnlyList<(string Title, int ThreadId)> topics)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string header = normalized switch
        {
            LanguageMirroringService.RussianLocale => "✅ Выделенные темы специалистов готовы:",
            LanguageMirroringService.CzechLocale => "✅ Vyhrazená vlákna specialistů jsou připravena:",
            _ => "✅ Your dedicated specialist threads are ready:",
        };
        string footer = normalized switch
        {
            LanguageMirroringService.RussianLocale => "Откройте нужную тему выше, чтобы общаться с выбранным специалистом. Команды: /topics, /patients, /dependant add.",
            LanguageMirroringService.CzechLocale => "Otevřete vybrané vlákno výše pro komunikaci s daným specialistou. Příkazy: /topics, /patients, /dependant add.",
            _ => "Open any thread above to chat with that specialist. Use /topics, /patients, or /dependant add at any time.",
        };

        return FormatTopicDirectoryMessage(header, topics, footer);
    }

    public static string RootThreadSpecialistHubMessage(
        string locale,
        IReadOnlyList<(string Title, int ThreadId)> topics)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string header = normalized switch
        {
            LanguageMirroringService.RussianLocale => "🧭 Каждый специалист работает в собственной отдельной теме (сообщения в корневом чате не обрабатываются):",
            LanguageMirroringService.CzechLocale => "🧭 Každý specialista má vlastní vyhrazené vlákno (zprávy v kořenovém chatu se nezpracovávají):",
            _ => "🧭 Each specialist runs in its own dedicated thread (messages in the root chat are not processed):",
        };
        string footer = normalized switch
        {
            LanguageMirroringService.RussianLocale => "Перейдите в одну из тем выше, либо отправьте /topics для проверки тем или /dependant add для добавления члена семьи.",
            LanguageMirroringService.CzechLocale => "Přejděte do některého z vláken výše, nebo pošlete /topics pro jejich kontrolu či /dependant add pro přidání člena domácnosti.",
            _ => "Open one of the threads above, or send /topics to refresh specialist threads or /dependant add to add a family member.",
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
            sb.AppendLine(CultureInfo.InvariantCulture, $"• {title} (#{threadId})");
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
        if (purpose == TopicPurpose.PersonalTrainer)
        {
            string modeNote = age.IsPediatric ? $" · {SafetyDisclaimers.GetPediatricBadge(normalized)}" : string.Empty;
            return normalized switch
            {
                LanguageMirroringService.RussianLocale => $"🏋️ {patient.DisplayName} (Персональный тренер · мед. контроль чтения активен{modeNote})",
                LanguageMirroringService.CzechLocale => $"🏋️ {patient.DisplayName} (Osobní trenér · lékařský bezpečnostní kontext aktivní{modeNote})",
                _ => $"🏋️ {patient.DisplayName} (Personal Trainer · Read-Only Medical Safety Active{modeNote})",
            };
        }

        string defaultAdultIcon = patient.Relationship == PatientRelationship.Self ? "👤" : "🩺";
        string icon = age.IsPediatric ? "🧒" : defaultAdultIcon;
        string pedBadge = age.IsPediatric ? $" · {SafetyDisclaimers.GetPediatricBadge(normalized)}" : string.Empty;
        return $"{icon} {patient.DisplayName} ({patient.Relationship} · {age.Years}y · {patient.SexAtBirth}{pedBadge})";
    }

    public static string FormatGeneralistTopicTitle(string displayName) =>
        $"🩺 Generalist — {displayName}";

    public static string FormatDependantTopicTitle(string displayName, bool isPediatric) =>
        isPediatric
            ? $"🧒 {displayName} (Pediatric)"
            : $"🩺 {displayName}";

    public static string FormatTrainerTopicTitle(string displayName) =>
        $"🏋️ Personal Trainer — {displayName}";

    public static string UnmappedTopicBlockedMessage(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "🛑 Эта тема форума не привязана ни к одному профилю пациента. Автоматический возврат к основному профилю отключён в целях безопасности. Привяжите тему к существующему профилю или создайте профиль иждивенца:",
            LanguageMirroringService.CzechLocale =>
                "🛑 Toto téma fóra není přiřazeno žádnému profilu pacienta. Automatické přepnutí na hlavní profil je z bezpečnostních důvodů zablokováno. Přiřaďte téma k existujícímu pacientovi nebo vytvořte nového člena domácnosti:",
            _ =>
                "🛑 This Forum Topic is not bound to any patient profile. Automatic fallback to your primary profile is blocked to prevent cross-patient contamination. Bind an existing patient or register a new dependant:",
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
                ? $"🚫 Загрузка медицинских PDF и снимков в теме Персонального тренера запрещена (файл не скачан и не сохранён). Пожалуйста, отправьте медицинские документы для {patientDisplayName} в основной Клинический чат (General, тема #0)."
                : $"🚫 Загрузка медицинских PDF и снимков в теме Персонального тренера запрещена (файл не скачан и не сохранён). Пожалуйста, отправьте медицинские документы в Клиническую тему Generalist профиля {patientDisplayName} (тема #{threadText}).",
            LanguageMirroringService.CzechLocale => isSelfGeneral
                ? $"🚫 Nahrávání lékařských PDF a snímků v tématu Osobního trenéra je zablokováno (soubor nebyl stažen ani uložen). Nahrajte prosím klinické dokumenty pro {patientDisplayName} v hlavním Klinickém chatu (General, vlákno #0)."
                : $"🚫 Nahrávání lékařských PDF a snímků v tématu Osobního trenéra je zablokováno (soubor nebyl stažen ani uložen). Nahrajte prosím klinické dokumenty v Klinickém tématu Generalist pacienta {patientDisplayName} (vlákno #{threadText}).",
            _ => isSelfGeneral
                ? $"🚫 Clinical PDF and image uploads are blocked inside the Personal Trainer Topic (zero files downloaded or stored). Please upload clinical documents for {patientDisplayName} in their Clinical Topic (General thread #0)."
                : $"🚫 Clinical PDF and image uploads are blocked inside the Personal Trainer Topic (zero files downloaded or stored). Please upload clinical documents in {patientDisplayName}'s Generalist / Clinical Topic (thread #{threadText}).",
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
                $"🛑 ЖЁСТКАЯ БЛОКИРОВКА НЕСОВПАДЕНИЯ ДАТЫ РОЖДЕНИЯ: дата рождения в документе ({docDobText}){nameClause} не совпадает с профилем активной темы {activePatient.DisplayName} ({activeDobText}). Импорт в активный профиль заблокирован без возможности принудительного обхода{matchHint}. Выберите действие:",
            LanguageMirroringService.CzechLocale =>
                $"🛑 TVRDÁ BLOKACE NESHODY DATA NAROZENÍ: datum narození v dokumentu ({docDobText}){nameClause} neodpovídá aktivnímu profilu {activePatient.DisplayName} ({activeDobText}). Import do aktivního pacienta je trvale zablokován{matchHint}. Zvolte bezpečné řešení:",
            _ =>
                $"🛑 HARD DOB MISMATCH BLOCK: document Date of Birth ({docDobText}){nameClause} conflicts with active Topic patient {activePatient.DisplayName} ({activeDobText}). Import into the active patient is strictly blocked{matchHint}. Choose how to handle this quarantined upload:",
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
                    $"⚠️ Дата рождения совпадает с {activePatient.DisplayName}, но имя в документе («{extractedName ?? "—"}») отличается. Подтвердить как вариант имени или удалить загрузку?",
                LanguageMirroringService.CzechLocale =>
                    $"⚠️ Datum narození souhlasí s {activePatient.DisplayName}, ale jméno v dokumentu („{extractedName ?? "—"}“) se liší. Potvrdit variantu jména nebo zahodit?",
                _ =>
                    $"⚠️ Date of Birth matches {activePatient.DisplayName}, but the printed name ('{extractedName ?? "—"}') differs. Confirm name alias for {activePatient.DisplayName} or discard?",
            };
        }

        return normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"⚠️ В заголовке документа отсутствует дата рождения. Подтвердите принадлежность профилю {activePatient.DisplayName}, перенаправьте или удалите загрузку:",
            LanguageMirroringService.CzechLocale =>
                $"⚠️ V záhlaví dokumentu chybí datum narození. Potvrďte, že patří pacientovi {activePatient.DisplayName}, přesměrujte jej nebo zahoďte:",
            _ =>
                $"⚠️ Document header does not contain a Date of Birth. Confirm ownership for {activePatient.DisplayName}, route to a dependant, or discard:",
        };
    }

    public static string GoalDisplayLabel(string locale, TrainingGoalType goalType) =>
        (LanguageMirroringService.NormalizeLocale(locale), goalType) switch
        {
            (LanguageMirroringService.RussianLocale, TrainingGoalType.Hypertrophy) => "💪 Гипертрофия",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.WeightGainHypertrophy) => "📈 Набор массы и гипертрофия",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.Strength) => "🏋️ Сила",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.FatLoss) => "🔥 Снижение жировой массы",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.BodyRecomposition) => "⚖️ Рекомпозиция",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.Endurance) => "🏃 Выносливость",
            (LanguageMirroringService.RussianLocale, TrainingGoalType.RehabMobility) => "🧘 Мобильность и ОФП",
            (LanguageMirroringService.RussianLocale, _) => "❤️ Общая физподготовка",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.Hypertrophy) => "💪 Hypertrofie",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.WeightGainHypertrophy) => "📈 Nabírání hmotnosti a hypertrofie",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.Strength) => "🏋️ Síla",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.FatLoss) => "🔥 Redukce tuku",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.BodyRecomposition) => "⚖️ Rekompozice",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.Endurance) => "🏃 Vytrvalost",
            (LanguageMirroringService.CzechLocale, TrainingGoalType.RehabMobility) => "🧘 Mobilita a kompenzace",
            (LanguageMirroringService.CzechLocale, _) => "❤️ Všeobecná kondice",
            (_, TrainingGoalType.Hypertrophy) => "💪 Hypertrophy",
            (_, TrainingGoalType.WeightGainHypertrophy) => "📈 Weight Gain & Hypertrophy",
            (_, TrainingGoalType.Strength) => "🏋️ Strength",
            (_, TrainingGoalType.FatLoss) => "🔥 Fat Loss",
            (_, TrainingGoalType.BodyRecomposition) => "⚖️ Body Recomposition",
            (_, TrainingGoalType.Endurance) => "🏃 Endurance",
            (_, TrainingGoalType.RehabMobility) => "🧘 Rehab & Mobility",
            _ => "❤️ General Fitness",
        };
}
