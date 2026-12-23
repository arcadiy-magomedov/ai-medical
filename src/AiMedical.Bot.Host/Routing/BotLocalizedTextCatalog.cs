using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Localization;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Deterministic localized plain-text catalog for <c>AiMedical.Bot.Host</c> enforcing same-language mirroring (ADR-005)
/// and strict zero-emoji physician-grade tone (ADR-012).
/// </summary>
internal static class BotLocalizedTextCatalog
{
    public static string PdfQuestionReceived(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Вижу ваш вопрос. Сначала прочитаю загруженные PDF, чтобы ответить с учётом результатов.",
            LanguageMirroringService.CzechLocale => "Mám váš dotaz. Nejdřív projdu nahrané PDF, abych mohl odpovědět podle výsledků.",
            LanguageMirroringService.UkrainianLocale => "Бачу ваше запитання. Спершу перегляну завантажені PDF, щоб врахувати результати.",
            LanguageMirroringService.GermanLocale => "Ich habe Ihre Frage erhalten. Ich lese zuerst die PDFs, um die Ergebnisse einzubeziehen.",
            LanguageMirroringService.SpanishLocale => "Recibí tu pregunta. Primero revisaré los PDF para tener en cuenta tus resultados.",
            LanguageMirroringService.FrenchLocale => "J’ai bien reçu votre question. Je lis les PDF pour tenir compte de vos résultats.",
            LanguageMirroringService.PolishLocale => "Mam Twoje pytanie. Najpierw przejrzę pliki PDF, żeby uwzględnić wyniki.",
            LanguageMirroringService.ItalianLocale => "Ho ricevuto la domanda. Prima leggo i PDF per tenere conto dei risultati.",
            LanguageMirroringService.PortugueseLocale => "Recebi sua pergunta. Vou ler os PDFs primeiro para levar os resultados em conta.",
            _ => "I've got your question. I'll read the PDFs first so I can take your results into account.",
        };

    public static string PdfQuestionIncomplete(string locale, bool needsConfirmation) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => needsConfirmation
                ? "Прежде чем я отвечу, подтвердите данные в отмеченных PDF и повторите вопрос."
                : "Не все PDF удалось прочитать для этого профиля. Проверьте профиль и отправьте недостающие файлы ещё раз вместе с вопросом.",
            LanguageMirroringService.CzechLocale => needsConfirmation
                ? "Nejdřív prosím potvrďte údaje v označených PDF a pak zopakujte dotaz."
                : "Nepodařilo se načíst všechny PDF pro tento profil. Zkontrolujte profil a pošlete chybějící soubory znovu s dotazem.",
            _ => needsConfirmation
                ? "I need your confirmation before I can use all the PDFs. Please check the marked uploads, then ask again."
                : "I couldn't read all the PDFs for this profile. Please check the profile and resend the missing files with your question.",
        };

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
        ExactClinicalAge age)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool isPediatric = selfProfile.IsDemographicsConfirmed && age.IsPediatric;
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(normalized, isPediatric);

        return normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                $"Здравствуйте, {selfProfile.DisplayName}! Чем могу помочь? Задайте вопрос или пришлите фото или PDF. Я учту вашу медицинскую историю.\n\n" +
                $"Рекомендация по приватности: включите автоудаление сообщений (24 ч - 7 дней) и отключите предпросмотр на экране блокировки.\n\n{disclaimer}",
            LanguageMirroringService.CzechLocale =>
                $"Vítejte, {selfProfile.DisplayName}! S čím vám můžu pomoct? Napište dotaz nebo pošlete fotku či PDF. Vezmu v úvahu i vaši zdravotní historii.\n\n" +
                $"Doporučení pro soukromí: zapněte automatické mazání zpráv (24 h - 7 dní) a vypněte náhledy na zamčené obrazovce.\n\n{disclaimer}",
            _ =>
                $"Hi, {selfProfile.DisplayName}! What's on your mind? You can ask a question or send a photo or PDF. I'll use your health history when it helps.\n\n" +
                $"Privacy tip: consider enabling a 24h-7d auto-delete timer and hiding lock-screen message previews.\n\n{disclaimer}",
        };
    }

    public static string FormatPatientContextHeader(
        string locale,
        PatientProfile patient,
        ExactClinicalAge age,
        TopicPurpose purpose)
    {
        _ = purpose;
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;

        if (!patient.IsDemographicsConfirmed)
        {
            return normalized switch
            {
                LanguageMirroringService.RussianLocale => $"{patient.DisplayName} — Медицинский консультант ({patient.Relationship})",
                LanguageMirroringService.CzechLocale => $"{patient.DisplayName} — Lékařský konzultant ({patient.Relationship})",
                _ => $"{patient.DisplayName} — Medical Consultant ({patient.Relationship})",
            };
        }

        string pedBadge = confirmedPediatric ? $" | {SafetyDisclaimers.GetPediatricBadge(normalized)}" : string.Empty;
        return $"{patient.DisplayName} ({patient.Relationship}, {age.Years}y, {patient.SexAtBirth}{pedBadge})";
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
                $"Несовпадение даты рождения: дата рождения в документе ({docDobText}){nameClause} не совпадает с активным профилем {activePatient.DisplayName} ({activeDobText}). Импорт в активный профиль заблокирован{matchHint}. Выберите действие:",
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
}
