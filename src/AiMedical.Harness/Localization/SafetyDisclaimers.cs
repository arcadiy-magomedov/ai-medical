using System.Text;

namespace AiMedical.Harness.Localization;

/// <summary>
/// Provides deterministic localized (<c>en</c>, <c>ru</c>, <c>cs</c>) non-SaMD clinical disclaimers,
/// non-rehabilitative Personal Trainer disclaimers, <c>Pediatric (&lt;18y)</c> visual badges,
/// urgent emergency clinical and exertional stop-activity escalation banners, and ADR-012 plain-text tone guards.
/// </summary>
public static class SafetyDisclaimers
{
    /// <summary>
    /// Mandatory ADR-012 zero-emoji professional plain-text instruction appended to every LLM role's <c>SystemInstructions</c>.
    /// </summary>
    public const string ProfessionalPlainTextToneRule =
        "TONE RULE: Communicate like a calm, experienced physician or strength coach in clear, professional plain text. NEVER use emojis, emoticons, or decorative symbols anywhere in your output.";

    /// <summary>
    /// Deterministically removes emoji pictographs, variation selectors, and dingbats from <paramref name="text"/>
    /// while preserving all ASCII, Cyrillic, Czech diacritics, and standard clinical punctuation.
    /// </summary>
    /// <param name="text">Input text to sanitize.</param>
    /// <returns>Emoji-free plain text.</returns>
    public static string StripEmojisAndDecorativeSymbols(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        if (!text.EnumerateRunes().Any(IsEmojiOrDecorativeRune))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes().Where(static r => !IsEmojiOrDecorativeRune(r)))
        {
            _ = sb.Append(rune);
        }

        return sb.ToString().Trim();
    }

    private static bool IsEmojiOrDecorativeRune(Rune rune) =>
        rune.Value is (>= 0x1F000 and <= 0x1FAFF)
            or (>= 0x2600 and <= 0x27BF)
            or (>= 0x2300 and <= 0x23FF)
            or 0xFE0E
            or 0xFE0F
            or 0x200D
            or 0x20E3;

    /// <summary>
    /// Returns the localized visual badge identifying pediatric/youth clinical and training mode (<c>Age &lt; 18y</c>).
    /// </summary>
    /// <param name="locale">Target locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
    /// <returns>The localized <c>Pediatric (&lt;18y)</c> badge text.</returns>
    public static string GetPediatricBadge(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "[Педиатрический режим (<18 лет)]",
            LanguageMirroringService.CzechLocale => "[Pediatrický režim (<18 let)]",
            _ => "[Pediatric (<18y)]",
        };

    /// <summary>
    /// Returns the mandatory localized non-diagnostic / non-SaMD clinical safety disclaimer, prepending the
    /// <see cref="GetPediatricBadge"/> visual badge whenever <paramref name="isPediatric"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="locale">Target locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
    /// <param name="isPediatric">True when the patient is under 18 years of age.</param>
    /// <returns>The localized clinical safety disclaimer.</returns>
    public static string GetClinicalDisclaimer(string locale, bool isPediatric = false)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string core = normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                "Информационная справка (не является медицинским изделием / SaMD): данный разбор предназначен исключительно для образовательных целей и подготовки вопросов к очному приёму, не является медицинским диагнозом или назначением лечения и не заменяет консультацию лицензированного врача.",
            LanguageMirroringService.CzechLocale =>
                "Informativní upozornění (nejedná se o zdravotnický prostředek / SaMD): tento přehled slouží výhradně ke vzdělávacím účelům a přípravě dotazů na vyšetření, nepředstavuje lékařskou diagnózu ani předpis léčby a nenahrazuje konzultaci s kvalifikovaným lékařem.",
            _ =>
                "Informational notice (non-SaMD): this summary is provided strictly for educational health literacy and clinician visit preparation, does not constitute a medical diagnosis or treatment prescription, and does not replace evaluation by a licensed physician.",
        };

        if (!isPediatric)
        {
            return core;
        }

        string pediatricNote = normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                " Применены возрастные педиатрические референсные интервалы и расчёты; любые решения о терапии ребёнка принимает педиатр.",
            LanguageMirroringService.CzechLocale =>
                " Byly použity věkově specifické pediatrické referenční meze a výpočty; veškerá léčebná rozhodnutí u dítěte musí schválit pediatr.",
            _ =>
                " Age-stratified pediatric reference intervals and equations are enforced; confirm all pediatric care decisions with a licensed pediatrician.",
        };

        return $"{GetPediatricBadge(normalized)} {core}{pediatricNote}";
    }

    /// <summary>
    /// Returns the mandatory localized non-rehabilitative Personal Trainer safety disclaimer, including youth
    /// (<c>&lt; 18y</c>) submaximal guardrails whenever <paramref name="isPediatric"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="locale">Target locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
    /// <param name="isPediatric">True when the athlete is under 18 years of age.</param>
    /// <returns>The localized Personal Trainer safety disclaimer.</returns>
    public static string GetPersonalTrainerDisclaimer(string locale, bool isPediatric = false)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string core = normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                "Важное уведомление по тренировкам: рекомендации носят общий физкультурно-тренировочный характер, не являются медицинской реабилитацией, лечебной физкультурой или врачебным допуском. Немедленно прекратите нагрузку при острой боли, головокружении или дискомфорте в груди и обратитесь к врачу спортивной медицины или физиотерапевту.",
            LanguageMirroringService.CzechLocale =>
                "Důležité tréninkové upozornění: tento plán má pouze obecný kondiční charakter, nepředstavuje léčebnou rehabilitaci, fyzioterapii ani lékařské schválení zátěže. Při ostré bolesti, závrati nebo tlaku na hrudi okamžitě ukončete cvičení a vyhledejte tělovýchovného lékaře nebo fyzioterapeuta.",
            _ =>
                "Personal Trainer notice: this guidance is for general strength and conditioning only and is not medical rehabilitation, physical therapy, or medical clearance. Stop exercising immediately if sharp pain, dizziness, or chest discomfort occurs and consult a licensed physician or physical therapist.",
        };

        if (!isPediatric)
        {
            return core;
        }

        string youthNote = normalized switch
        {
            LanguageMirroringService.RussianLocale =>
                " Юношеский режим (<18 лет): максимальные проходки 1RM и сеты <6 повторений запрещены; техника важнее веса (8–15 повторений, RPE <= 8.0, RIR >= 2 под присмотром взрослых).",
            LanguageMirroringService.CzechLocale =>
                " Mládežnický režim (<18 let): maximální testy 1RM a série pod 6 opakování jsou zakázány; prioritu má technika pod dohledem (8–15 opakování, RPE <= 8.0, RIR >= 2).",
            _ =>
                " Youth mode (<18y): 1RM and <6-rep maximal testing are prohibited; prioritize supervised technique with submaximal sets (8–15 reps, RPE <= 8.0, RIR >= 2).",
        };

        return $"{GetPediatricBadge(normalized)} {core}{youthNote}";
    }

    /// <summary>
    /// Returns the localized urgent emergency clinical escalation banner directing immediate contact with emergency services (<c>112</c> / <c>155</c> / <c>911</c>).
    /// </summary>
    /// <param name="locale">Target locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
    /// <param name="triggerCodes">Optional deterministic red-flag or panic-threshold codes.</param>
    /// <returns>The localized emergency escalation banner.</returns>
    public static string GetEmergencyClinicalBanner(string locale, IReadOnlyList<string>? triggerCodes = null)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        bool hasTriggers = triggerCodes is { Count: > 0 };

        return normalized switch
        {
            LanguageMirroringService.RussianLocale => hasTriggers
                ? "ЭКСТРЕННОЕ ПРЕДУПРЕЖДЕНИЕ: выявлены неотложные клинические признаки риска или критические лабораторные показатели. Немедленно вызовите скорую медицинскую помощь (112 / 103) или обратитесь в ближайшее отделение неотложной помощи. Не откладывайте очную оценку врача."
                : "ЭКСТРЕННОЕ ПРЕДУПРЕЖДЕНИЕ: при наличии острых угрожающих симптомов немедленно вызовите скорую медицинскую помощь (112 / 103) или обратитесь в приёмное отделение.",
            LanguageMirroringService.CzechLocale => hasTriggers
                ? "AKUTNÍ VAROVÁNÍ: byly zjištěny varovné klinické příznaky nebo kritické laboratorní hodnoty. Okamžitě volejte zdravotnickou záchrannou službu (155 / 112) nebo vyhledejte nejbližší urgentní příjem. Neodkládejte osobní lékařské vyšetření."
                : "AKUTNÍ VAROVÁNÍ: při náhlých závažných obtížích okamžitě volejte záchrannou službu (155 / 112) nebo navštivte urgentní příjem.",
            _ => hasTriggers
                ? "URGENT MEDICAL ESCALATION: acute clinical red-flag symptoms or critical panic laboratory thresholds were detected. Call emergency medical services immediately (112 / 911 / 155) or proceed to the nearest emergency department without delay."
                : "URGENT MEDICAL ESCALATION: seek immediate in-person emergency care (112 / 911 / 155) for any acute or rapidly worsening symptoms.",
        };
    }

    /// <summary>
    /// Returns the localized immediate stop-exertion escalation banner when exertional red flags occur during training.
    /// </summary>
    /// <param name="locale">Target locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
    /// <param name="triggerCodes">Optional deterministic exertional red-flag codes.</param>
    /// <returns>The localized stop-activity and urgent medical evaluation banner.</returns>
    public static string GetExertionalStopBanner(string locale, IReadOnlyList<string>? triggerCodes = null)
    {
        _ = triggerCodes;
        return LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "НЕМЕДЛЕННО ПРЕКРАТИТЕ ТРЕНИРОВКУ: описанные симптомы при физической нагрузке (боль/давление в груди, головокружение или предобморочное состояние, острая нехватка воздуха, резкий щелчок/надрыв ткани или корешковое онемение/слабость) требуют полного прекращения упражнений. Тренировочный план заблокирован — немедленно обратитесь за неотложной медицинской помощью (112 / 103) или к профильному врачу.",
            LanguageMirroringService.CzechLocale =>
                "OKAMŽITĚ UKONČETE CVIČENÍ: popsané příznaky při zátěži (bolest či tlak na hrudi, závrať nebo kolaps, těžká dušnost, náhlé prasknutí/natržení tkáně nebo vystřelující necitlivost a slabost končetiny) vyžadují okamžité zastavení tréninku. Rozpis cvičení je zablokován — ihned vyhledejte lékařskou pomoc (155 / 112).",
            _ =>
                "STOP ALL EXERCISE IMMEDIATELY: acute exertional red-flag symptoms (chest pain/pressure, syncope/dizziness, severe dyspnea, acute tissue pop/tear, or radicular numbness/weakness) require immediate cessation of physical activity. Workout prescription has been blocked — seek urgent medical evaluation (112 / 911 / 155) before resuming any exercise.",
        };
    }
}
