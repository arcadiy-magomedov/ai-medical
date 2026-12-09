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
                $"Добро пожаловать, {selfProfile.DisplayName}. Ваш личный медицинский консультант готов к работе.\n\n" +
                "Отправьте PDF или фото анализов, выписки или симптомов, либо просто задайте вопрос в чате — нужная клиническая специализация (терапия, диабетология, нутрициология, дерматология, гастроэнтерология, педиатрия) подключается автоматически.\n\n" +
                $"Рекомендация по приватности: включите автоудаление сообщений (24 ч - 7 дней) и отключите предпросмотр на экране блокировки.\n\n{disclaimer}",
            LanguageMirroringService.CzechLocale =>
                $"Vítejte, {selfProfile.DisplayName}. Váš osobní lékařský konzultant je připraven.\n\n" +
                "Nahrajte PDF nebo fotografii laboratorních výsledků, lékařské zprávy či příznaků, nebo rovnou napište svůj dotaz — potřebná specializace (praktický lékař, diabetologie, výživa, dermatologie, gastroenterologie, pediatrie) se zvolí automaticky.\n\n" +
                $"Doporučení pro soukromí: zapněte automatické mazání zpráv (24 h - 7 dní) a vypněte náhledy na zamčené obrazovce.\n\n{disclaimer}",
            _ =>
                $"Welcome, {selfProfile.DisplayName}. Your private medical consultant is ready.\n\n" +
                "Upload a lab PDF, specialist report, or clinical photo, or ask any health question directly — the appropriate specialty focus (general medicine, diabetology, clinical nutrition, dermatology, gastroenterology, pediatrics) is selected automatically.\n\n" +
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
