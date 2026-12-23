using System.Collections.Frozen;
using System.Runtime.InteropServices;
using System.Text;

namespace AiMedical.Harness.Localization;

/// <summary>
/// Provides deterministic localized non-SaMD clinical disclaimers,
/// <c>Pediatric (&lt;18y)</c> visual badges, urgent emergency clinical escalation banners,
/// and ADR-012 plain-text tone guards across <c>en</c>, <c>ru</c>, <c>cs</c>, <c>uk</c>, <c>de</c>, <c>es</c>, <c>fr</c>, <c>pl</c>, <c>it</c>, and <c>pt</c>.
/// </summary>
public static class SafetyDisclaimers
{
    /// <summary>
    /// Mandatory ADR-012 zero-emoji professional plain-text instruction appended to every LLM role's <c>SystemInstructions</c>.
    /// </summary>
    public const string ProfessionalPlainTextToneRule =
        "TONE RULE: Be warm, calm and direct. Use everyday words and speak to the person, not about a case. NEVER use emojis, emoticons, or decorative symbols anywhere in your output.";

    private const string DefaultPediatricBadge = "[Pediatric (<18y)]";

    private static readonly LocalizedDisclaimerEntry _englishClinicalEntry = new(
        "Informational notice (non-SaMD): this summary is provided strictly for educational health literacy and clinician visit preparation, does not constitute a medical diagnosis or treatment prescription, and does not replace evaluation by a licensed physician.",
        " Age-stratified pediatric reference intervals and equations are enforced; confirm all pediatric care decisions with a licensed pediatrician.");

    private static readonly LocalizedEmergencyBannerEntry _englishEmergencyEntry = new(
        "URGENT MEDICAL ESCALATION: acute clinical red-flag symptoms or critical panic laboratory thresholds were detected. Call emergency medical services immediately (112 / 911 / 155) or proceed to the nearest emergency department without delay.",
        "URGENT MEDICAL ESCALATION: seek immediate in-person emergency care (112 / 911 / 155) for any acute or rapidly worsening symptoms.");

    private static readonly FrozenDictionary<string, string> _pediatricBadges = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = DefaultPediatricBadge,
        [LanguageMirroringService.RussianLocale] = "[Педиатрический режим (<18 лет)]",
        [LanguageMirroringService.CzechLocale] = "[Pediatrický režim (<18 let)]",
        [LanguageMirroringService.UkrainianLocale] = "[Педіатричний режим (<18 років)]",
        [LanguageMirroringService.GermanLocale] = "[Pädiatrischer Modus (<18 J.)]",
        [LanguageMirroringService.SpanishLocale] = "[Modo pediátrico (<18 años)]",
        [LanguageMirroringService.FrenchLocale] = "[Mode pédiatrique (<18 ans)]",
        [LanguageMirroringService.PolishLocale] = "[Tryb pediatryczny (<18 lat)]",
        [LanguageMirroringService.ItalianLocale] = "[Modalità pediatrica (<18 anni)]",
        [LanguageMirroringService.PortugueseLocale] = "[Modo pediátrico (<18 anos)]",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, LocalizedDisclaimerEntry> _clinicalDisclaimers = new Dictionary<string, LocalizedDisclaimerEntry>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = _englishClinicalEntry,
        [LanguageMirroringService.RussianLocale] = new(
            "Информационная справка (не является медицинским изделием / SaMD): данный разбор предназначен исключительно для образовательных целей и подготовки вопросов к очному приёму, не является медицинским диагнозом или назначением лечения и не заменяет консультацию лицензированного врача.",
            " Применены возрастные педиатрические референсные интервалы и расчёты; любые решения о терапии ребёнка принимает педиатр."),
        [LanguageMirroringService.CzechLocale] = new(
            "Informativní upozornění (nejedná se o zdravotnický prostředek / SaMD): tento přehled slouží výhradně ke vzdělávacím účelům a přípravě dotazů na vyšetření, nepředstavuje lékařskou diagnózu ani předpis léčby a nenahrazuje konzultaci s kvalifikovaným lékařem.",
            " Byly použity věkově specifické pediatrické referenční meze a výpočty; veškerá léčebná rozhodnutí u dítěte musí schválit pediatr."),
        [LanguageMirroringService.UkrainianLocale] = new(
            "Інформаційна довідка (не є медичним виробом / SaMD): цей огляд призначений виключно для освітніх цілей і підготовки запитань до очного прийому, не є медичним діагнозом чи призначенням лікування та не замінює консультацію ліцензованого лікаря.",
            " Застосовано вікові педіатричні референсні інтервали та розрахунки; усі рішення щодо лікування дитини ухвалює педіатр."),
        [LanguageMirroringService.GermanLocale] = new(
            "Informationelle Hinweise (kein Medizinprodukt / SaMD): Diese Übersicht dient ausschließlich der gesundheitlichen Aufklärung und Vorbereitung eines Arztgesprächs, stellt keine medizinische Diagnose oder Therapieverordnung dar und ersetzt keine Untersuchung durch approbierte Ärztinnen oder Ärzte.",
            " Altersstratifizierte pädiatrische Referenzbereiche und Formeln wurden angewendet; alle Behandlungsentscheidungen bei Kindern sind kinderärztlich abzuklären."),
        [LanguageMirroringService.SpanishLocale] = new(
            "Aviso informativo (no es producto sanitario / SaMD): este resumen se ofrece únicamente con fines educativos y de preparación para la consulta médica, no constituye diagnóstico ni prescripción terapéutica y no sustituye la valoración presencial por un médico colegiado.",
            " Se aplican intervalos de referencia y ecuaciones pediátricas ajustadas por edad; confirme toda decisión clínica infantil con un pediatra."),
        [LanguageMirroringService.FrenchLocale] = new(
            "Avis informatif (hors dispositif médical / SaMD) : cette synthèse est fournie uniquement à titre éducatif pour préparer une consultation médicale, ne constitue ni un diagnostic ni une prescription et ne remplace pas l'évaluation d'un médecin diplômé.",
            " Des intervalles de référence et formules pédiatriques adaptés à l'âge sont appliqués ; toute décision concernant un enfant relève d'un pédiatre."),
        [LanguageMirroringService.PolishLocale] = new(
            "Informacja edukacyjna (nie jest wyrobem medycznym / SaMD): niniejsze podsumowanie służy wyłącznie celom edukacyjnym oraz przygotowaniu pytań na wizytę lekarską, nie stanowi diagnozy medycznej ani zalecenia leczenia i nie zastępuje konsultacji z lekarzem.",
            " Zastosowano pediatryczne zakresy referencyjne i wzory dostosowane do wieku; wszelkie decyzje terapeutyczne u dziecka wymagają oceny pediatry."),
        [LanguageMirroringService.ItalianLocale] = new(
            "Nota informativa (non dispositivo medico / SaMD): questo riepilogo è fornito esclusivamente a scopo educativo e per preparare il colloquio clinico, non costituisce diagnosi medica né prescrizione terapeutica e non sostituisce la valutazione di un medico abilitato.",
            " Sono applicati intervalli di riferimento ed equazioni pediatriche specifici per età; ogni decisione clinica pediatrica va confermata dal pediatra."),
        [LanguageMirroringService.PortugueseLocale] = new(
            "Aviso informativo (não constitui dispositivo médico / SaMD): este resumo destina-se exclusivamente à literacia em saúde e preparação para consulta médica, não representa diagnóstico nem prescrição de tratamento e não substitui a avaliação por um médico habilitado.",
            " Foram aplicados intervalos de referência e equações pediátricas ajustados à idade; confirme todas as decisões pediátricas com um pediatra."),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, LocalizedEmergencyBannerEntry> _emergencyBanners = new Dictionary<string, LocalizedEmergencyBannerEntry>(StringComparer.Ordinal)
    {
        [LanguageMirroringService.EnglishLocale] = _englishEmergencyEntry,
        [LanguageMirroringService.RussianLocale] = new(
            "ЭКСТРЕННОЕ ПРЕДУПРЕЖДЕНИЕ: выявлены неотложные клинические признаки риска или критические лабораторные показатели. Немедленно вызовите скорую медицинскую помощь (112 / 103) или обратитесь в ближайшее отделение неотложной помощи. Не откладывайте очную оценку врача.",
            "ЭКСТРЕННОЕ ПРЕДУПРЕЖДЕНИЕ: при наличии острых угрожающих симптомов немедленно вызовите скорую медицинскую помощь (112 / 103) или обратитесь в приёмное отделение."),
        [LanguageMirroringService.CzechLocale] = new(
            "AKUTNÍ VAROVÁNÍ: byly zjištěny varovné klinické příznaky nebo kritické laboratorní hodnoty. Okamžitě volejte zdravotnickou záchrannou službu (155 / 112) nebo vyhledejte nejbližší urgentní příjem. Neodkládejte osobní lékařské vyšetření.",
            "AKUTNÍ VAROVÁNÍ: při náhlých závažných obtížích okamžitě volejte záchrannou službu (155 / 112) nebo navštivte urgentní příjem."),
        [LanguageMirroringService.UkrainianLocale] = new(
            "ЕКСТРЕНЕ ПОПЕРЕДЖЕННЯ: виявлено невідкладні клінічні ознаки ризику або критичні лабораторні показники. Негайно викличте екстрену медичну допомогу (112 / 103) або зверніться до найближчого відділення невідкладної допомоги.",
            "ЕКСТРЕНЕ ПОПЕРЕДЖЕННЯ: за наявності гострих загрозливих симптомів негайно викличте екстрену медичну допомогу (112 / 103) або зверніться до приймального відділення."),
        [LanguageMirroringService.GermanLocale] = new(
            "DRINGENDER MEDIZINISCHER NOTFALLHINWEIS: Akute klinische Warnzeichen oder kritische Laborwerte wurden erkannt. Verständigen Sie sofort den Rettungsdienst (112) oder suchen Sie unverzüglich die nächste Notaufnahme auf.",
            "DRINGENDER MEDIZINISCHER NOTFALLHINWEIS: Suchen Sie bei akuten oder rasch zunehmenden Beschwerden sofort den Rettungsdienst (112) oder eine Notaufnahme auf."),
        [LanguageMirroringService.SpanishLocale] = new(
            "ALERTA MÉDICA URGENTE: se detectaron síntomas clínicos de alarma o valores críticos de laboratorio. Llame de inmediato a emergencias médicas (112 / 911) o acuda al servicio de urgencias más cercano sin demora.",
            "ALERTA MÉDICA URGENTE: ante síntomas agudos o de rápido empeoramiento, acuda de inmediato a urgencias (112 / 911)."),
        [LanguageMirroringService.FrenchLocale] = new(
            "ALERTE MÉDICALE URGENTE : des signes cliniques d'alarme ou des valeurs biologiques critiques ont été détectés. Appelez immédiatement les services d'urgence (112 / 15) ou rendez-vous sans délai aux urgences les plus proches.",
            "ALERTE MÉDICALE URGENTE : en cas de symptômes aigus ou s'aggravant rapidement, contactez immédiatement les urgences médicales (112 / 15)."),
        [LanguageMirroringService.PolishLocale] = new(
            "PILNE OSTRZEŻENIE MEDYCZNE: wykryto ostre objawy alarmowe lub krytyczne wartości laboratoryjne. Niezwłocznie zadzwoń pod numer alarmowy (112 / 999) lub udaj się na najbliższy szpitalny oddział ratunkowy.",
            "PILNE OSTRZEŻENIE MEDYCZNE: w razie ostrych lub szybko nasilających się objawów natychmiast wezwij pogotowie ratunkowe (112 / 999)."),
        [LanguageMirroringService.ItalianLocale] = new(
            "AVVISO MEDICO URGENTE: rilevati sintomi clinici di allarme o valori di laboratorio critici. Contattare immediatamente il soccorso sanitario di emergenza (112 / 118) o recarsi subito al pronto soccorso più vicino.",
            "AVVISO MEDICO URGENTE: in presenza di sintomi acuti o in rapido peggioramento, rivolgersi immediatamente ai servizi di emergenza (112 / 118)."),
        [LanguageMirroringService.PortugueseLocale] = new(
            "ALERTA MÉDICO URGENTE: foram detetados sinais clínicos de alarme ou valores laboratoriais críticos. Ligue imediatamente para os serviços de emergência médica (112 / 192) ou dirija-se sem demora à urgência mais próxima.",
            "ALERTA MÉDICO URGENTE: perante sintomas agudos ou de agravamento rápido, procure assistência médica de emergência imediata (112 / 192)."),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Returns <see langword="true"/> when <see cref="SafetyDisclaimers"/> contains a pre-translated native template for <paramref name="locale"/>.
    /// </summary>
    /// <param name="locale">Candidate BCP-47 locale tag.</param>
    /// <returns><see langword="true"/> if a pre-translated native template exists; otherwise, <see langword="false"/>.</returns>
    public static bool HasLocalizedCatalog(string? locale) =>
        _clinicalDisclaimers.ContainsKey(LanguageMirroringService.NormalizeLocale(locale));

    /// <summary>
    /// Deterministically removes emoji pictographs, variation selectors, and dingbats from <paramref name="text"/>
    /// while preserving all ASCII, Cyrillic, European diacritics, CJK/RTL scripts, and standard clinical punctuation.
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
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <returns>The localized <c>Pediatric (&lt;18y)</c> badge text.</returns>
    public static string GetPediatricBadge(string locale) =>
        _pediatricBadges.GetValueOrDefault(LanguageMirroringService.NormalizeLocale(locale), DefaultPediatricBadge);

    /// <summary>
    /// Returns the mandatory localized non-diagnostic / non-SaMD clinical safety disclaimer, prepending the
    /// <see cref="GetPediatricBadge"/> visual badge whenever <paramref name="isPediatric"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <param name="isPediatric">True when the patient is under 18 years of age.</param>
    /// <returns>The localized clinical safety disclaimer.</returns>
    public static string GetClinicalDisclaimer(string locale, bool isPediatric = false)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        LocalizedDisclaimerEntry entry = _clinicalDisclaimers.GetValueOrDefault(normalized, _englishClinicalEntry);
        return isPediatric
            ? $"{GetPediatricBadge(normalized)} {entry.Core}{entry.PediatricSuffix}"
            : entry.Core;
    }

    /// <summary>
    /// Returns the localized urgent emergency clinical escalation banner directing immediate contact with emergency services (<c>112</c> / <c>155</c> / <c>911</c>).
    /// </summary>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <param name="triggerCodes">Optional deterministic red-flag or panic-threshold codes.</param>
    /// <returns>The localized emergency escalation banner.</returns>
    public static string GetEmergencyClinicalBanner(string locale, IReadOnlyList<string>? triggerCodes = null)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        LocalizedEmergencyBannerEntry entry = _emergencyBanners.GetValueOrDefault(normalized, _englishEmergencyEntry);
        return triggerCodes is { Count: > 0 } ? entry.WithTriggers : entry.Generic;
    }

    internal static string GetOngoingCriticalLabReminder(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Если врач ещё не оценил прежний критический результат, немедленно обратитесь за экстренной помощью (112 / 103).",
            LanguageMirroringService.CzechLocale => "Pokud lékař dosud neposoudil předchozí kritický výsledek, ihned vyhledejte neodkladnou pomoc (155 / 112).",
            LanguageMirroringService.EnglishLocale => "If the earlier critical result hasn't been assessed, seek emergency care now (112 / 911 / 155).",
            _ => GetEmergencyClinicalBanner(locale, ["RED_FLAG_CRITICAL_PANIC_LAB"]),
        };

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LocalizedDisclaimerEntry(string Core, string PediatricSuffix);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LocalizedEmergencyBannerEntry(string WithTriggers, string Generic);
}
