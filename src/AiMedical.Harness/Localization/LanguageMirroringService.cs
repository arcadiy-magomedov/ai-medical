using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Training;

namespace AiMedical.Harness.Localization;

/// <summary>
/// Deterministic script, diacritic, and lexical locale detector and ADR-005 output language-purity verifier
/// inspecting user message text (never uploaded PDF languages) across <c>en</c>, <c>ru</c>, <c>cs</c>, <c>uk</c>,
/// <c>de</c>, <c>es</c>, <c>fr</c>, <c>pl</c>, <c>it</c>, <c>pt</c>, and explicit ISO-639 / BCP-47 user language tags.
/// </summary>
public sealed partial class LanguageMirroringService
{
    /// <summary>
    /// Canonical English locale code.
    /// </summary>
    public const string EnglishLocale = "en";

    /// <summary>
    /// Canonical Russian locale code.
    /// </summary>
    public const string RussianLocale = "ru";

    /// <summary>
    /// Canonical Czech locale code.
    /// </summary>
    public const string CzechLocale = "cs";

    /// <summary>
    /// Canonical Ukrainian locale code.
    /// </summary>
    public const string UkrainianLocale = "uk";

    /// <summary>
    /// Canonical German locale code.
    /// </summary>
    public const string GermanLocale = "de";

    /// <summary>
    /// Canonical Spanish locale code.
    /// </summary>
    public const string SpanishLocale = "es";

    /// <summary>
    /// Canonical French locale code.
    /// </summary>
    public const string FrenchLocale = "fr";

    /// <summary>
    /// Canonical Polish locale code.
    /// </summary>
    public const string PolishLocale = "pl";

    /// <summary>
    /// Canonical Italian locale code.
    /// </summary>
    public const string ItalianLocale = "it";

    /// <summary>
    /// Canonical Portuguese locale code.
    /// </summary>
    public const string PortugueseLocale = "pt";

    private static readonly FrozenDictionary<string, string> _languageAliasMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["cz"] = CzechLocale,
        ["ua"] = UkrainianLocale,
        ["iw"] = "he",
        ["in"] = "id",
        ["ji"] = "yi",
        ["english"] = EnglishLocale,
        ["russian"] = RussianLocale,
        ["czech"] = CzechLocale,
        ["ukrainian"] = UkrainianLocale,
        ["german"] = GermanLocale,
        ["deutsch"] = GermanLocale,
        ["spanish"] = SpanishLocale,
        ["espanol"] = SpanishLocale,
        ["español"] = SpanishLocale,
        ["french"] = FrenchLocale,
        ["francais"] = FrenchLocale,
        ["français"] = FrenchLocale,
        ["polish"] = PolishLocale,
        ["polski"] = PolishLocale,
        ["italian"] = ItalianLocale,
        ["italiano"] = ItalianLocale,
        ["portuguese"] = PortugueseLocale,
        ["portugues"] = PortugueseLocale,
        ["português"] = PortugueseLocale,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _cyrillicLocales = new[]
    {
        RussianLocale, UkrainianLocale, "be", "bg", "mk", "kk", "ky", "mn", "tg",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _nonLatinNonCyrillicLocales = new[]
    {
        "ar", "fa", "ur", "he", "yi", "el", "hi", "bn", "pa", "gu", "ta", "te",
        "kn", "ml", "si", "th", "lo", "km", "my", "ka", "hy", "am", "ja", "ko", "zh",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<char> _czechDiacritics = new[]
    {
        'ě', 'š', 'č', 'ř', 'ž', 'ý', 'á', 'í', 'é', 'ú', 'ů', 'ď', 'ť', 'ň',
        'Ě', 'Š', 'Č', 'Ř', 'Ž', 'Ý', 'Á', 'Í', 'É', 'Ú', 'Ů', 'Ď', 'Ť', 'Ň',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _czechExclusiveChars = new[]
    {
        'ě', 'ř', 'ů', 'ď', 'ť', 'ň', 'ý', 'Ě', 'Ř', 'Ů', 'Ď', 'Ť', 'Ň', 'Ý',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _czechCaronChars = new[]
    {
        'č', 'š', 'ž', 'Č', 'Š', 'Ž',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _acuteVowelChars = new[]
    {
        'á', 'é', 'í', 'ú', 'Á', 'É', 'Í', 'Ú',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _polishExclusiveChars = new[]
    {
        'ą', 'ć', 'ę', 'ł', 'ń', 'ś', 'ź', 'ż', 'Ą', 'Ć', 'Ę', 'Ł', 'Ń', 'Ś', 'Ź', 'Ż',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _germanUmlautChars = new[]
    {
        'ä', 'ö', 'ü', 'Ä', 'Ö', 'Ü',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _spanishExclusiveChars = new[]
    {
        'ñ', 'Ñ', '¿', '¡',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _frenchLigatureChars = new[]
    {
        'œ', 'Œ', 'æ', 'Æ',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _frenchCedillaCircumflexChars = new[]
    {
        'ç', 'Ç', 'ê', 'Ê', 'î', 'Î', 'û', 'Û', 'ë', 'Ë', 'ï', 'Ï',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _graveAccentChars = new[]
    {
        'à', 'À', 'è', 'È', 'ù', 'Ù',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _italianGraveChars = new[]
    {
        'ì', 'Ì', 'ò', 'Ò',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _portugueseTildeChars = new[]
    {
        'ã', 'Ã', 'õ', 'Õ',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _portugueseCircumflexCedillaChars = new[]
    {
        'ç', 'Ç', 'â', 'Â', 'ê', 'Ê', 'ô', 'Ô',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _ukrainianCyrillicChars = new[]
    {
        'і', 'ї', 'є', 'ґ', 'І', 'Ї', 'Є', 'Ґ',
    }.ToFrozenSet();

    private static readonly FrozenSet<char> _russianOnlyCyrillicChars = new[]
    {
        'ы', 'ъ', 'э', 'ё', 'Ы', 'Ъ', 'Э', 'Ё',
    }.ToFrozenSet();

    private static readonly FrozenSet<string> _ukrainianLexicon = new[]
    {
        "ПРИВІТ", "ВІТАЮ", "ДОБРИЙ", "БУДЬ", "ЛАСКА", "ДЯКУЮ", "ЧОМУ", "ЩО", "ЯКІ",
        "ЦЕ", "МЕНЕ", "МІЙ", "МОЇ", "МОЇХ", "МАЮ", "АНАЛІЗИ", "АНАЛІЗ", "КРОВІ",
        "ПОКАЗНИКИ", "РЕЗУЛЬТАТИ", "ЛІКАР", "ЛІКАРЯ", "БІЛЬ", "БОЛИТЬ", "ЩИТОПОДІБНОЇ",
        "НИРОК", "ПЕЧІНКИ", "ТРЕНУВАННЯ", "ВПРАВИ", "ПІДХОДИ", "ПОВТОРЕННЯ",
        "ДОПОМОЖІТЬ", "ПОЯСНІТЬ", "ПЕРЕВІР", "ПОДИВИСЬ", "ОЦІНИ", "РОЗШИФРУЙ",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _russianLexicon = new[]
    {
        "ПРИВЕТ", "ЗДРАВСТВУЙТЕ", "ПОЖАЛУЙСТА", "СПАСИБО", "ПОЧЕМУ", "ЧТО", "КАКИЕ",
        "ЭТО", "МЕНЯ", "МОИ", "МОИХ", "АНАЛИЗЫ", "АНАЛИЗ", "КРОВИ", "ПОКАЗАТЕЛИ",
        "РЕЗУЛЬТАТЫ", "ВРАЧ", "ВРАЧА", "БОЛИТ", "ЩИТОВИДНОЙ", "ПОЧЕК", "ПЕЧЕНИ",
        "ТРЕНИРОВКА", "ТРЕНИРОВКИ", "УПРАЖНЕНИЯ", "ПОДХОДЫ", "ПОВТОРЕНИЯ",
        "ПОМОГИ", "ОБЪЯСНИ", "ПРОВЕРЬ", "ПОСМОТРИ", "ОЦЕНИ", "РАСШИФРУЙ",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _czechLexicon = new[]
    {
        "PROČ", "PROC", "MÁM", "MAM", "JSEM", "PROSÍM", "PROSIM", "VÝSLEDKY", "VYSLEDKY",
        "KREV", "KRVE", "KREVNÍ", "KREVNI", "BOLEST", "BOLÍ", "BOLI", "TRÉNINK", "TRENINK",
        "KOLIK", "DÍTĚ", "DITE", "LÉKAŘ", "LEKAR", "LÉKAŘE", "LEKARE", "HODNOTA", "HODNOTY",
        "ZVÝŠENÝ", "ZVYSENY", "ZVÝŠENÁ", "SNÍŽENÝ", "SÉRIE", "SERIE", "OPAKOVÁNÍ", "OPAKOVANI",
        "DŘEP", "DREP", "DŘEPY", "MRTVÝ", "MRTVY", "TAH", "TLAK", "SHYBY", "KLIKY", "DNES",
        "VČERA", "VCERA", "JAK", "KDYŽ", "KDYZ", "NEBO", "MŮŽE", "MUZE", "DOBRÝ", "AHOJ",
        "ANALÝZA", "ROZBOR", "DOPORUČENÍ", "DOPORUCENI", "UŽÍVÁNÍ", "DÁVKOVÁNÍ", "CVIČENÍ",
        "CVIK", "CVIKY", "ZÁTĚŽ", "ZATEZ", "RAMENO", "KOLENO", "ZÁDA", "ZADA", "REŽIM", "REZIM",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _polishLexicon = new[]
    {
        "CZEŚĆ", "CZESC", "DZIĘKUJĘ", "DZIEKUJE", "PROSZĘ", "PROSZE", "DLACZEGO", "JAKIE",
        "CZY", "JEST", "MOJE", "MOICH", "MÓJ", "MOJA", "WYNIKI", "WYNIKÓW", "WYNIKOW",
        "BADANIA", "BADAŃ", "BADAN", "KRWI", "LEKARZ", "LEKARZA", "BÓL", "TARCZYCY",
        "NEREK", "WĄTROBY", "TRENING", "TRENINGU", "TRENINGOWY", "ĆWICZENIA", "CWICZENIA",
        "POWTÓRZEŃ", "POWTORZEN", "SPRAWDŹ", "SPRAWDZ", "OCEŃ", "WYJAŚNIJ",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _germanLexicon = new[]
    {
        "HALLO", "GUTEN", "BITTE", "DANKE", "ICH", "MEIN", "MEINE", "MEINEN", "MEINER",
        "WARUM", "WIE", "WAS", "SIND", "HABE", "HABEN", "KANN", "KANNST", "KÖNNEN", "KOENNEN",
        "NICHT", "UND", "ODER", "ABER", "FÜR", "FUER", "MIT", "BEI", "VON", "NACH", "ÜBER",
        "BLUTWERTE", "BLUTBILD", "LABORWERTE", "SCHILDDRÜSE", "SCHILDDRUESE", "NIEREN", "LEBER",
        "SCHMERZEN", "ARZT", "ÄRZTIN", "TRAININGSPLAN", "ÜBUNGEN", "UEBUNGEN", "WIEDERHOLUNGEN",
        "SÄTZE", "SAETZE", "ERKLÄRE", "ERKLAERE", "PRÜFE", "PRUEFE", "BEDEUTET", "ERHÖHT",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _spanishLexicon = new[]
    {
        "HOLA", "BUENOS", "DÍAS", "GRACIAS", "FAVOR", "QUÉ", "CÓMO", "CUÁNDO", "DÓNDE",
        "PORQUE", "PARA", "PERO", "CON", "SIN", "MIS", "MÍO", "TENGO", "TIENE", "ESTOY",
        "ESTÁ", "ESTÁN", "PUEDES", "PUEDE", "EXPLICAR", "REVISAR", "SANGRE", "ANÁLISIS",
        "ANALISIS", "RESULTADOS", "VALORES", "MÉDICO", "DOLOR", "ENTRENAMIENTO", "RUTINA",
        "EJERCICIOS", "REPETICIONES", "TIROIDES", "RIÑÓN", "HÍGADO",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _frenchLexicon = new[]
    {
        "BONJOUR", "SALUT", "MERCI", "POURQUOI", "COMMENT", "QUAND", "AVEC", "SANS",
        "DANS", "POUR", "MAIS", "DONC", "MES", "MON", "VOS", "VOTRE", "SUIS", "AVEZ",
        "POUVEZ", "PEUX", "EXPLIQUER", "VÉRIFIER", "VERIFIER", "RÉSULTATS", "RESULTATS",
        "ANALYSES", "SANGUIN", "SANGUINE", "SANG", "BILAN", "MÉDECIN", "MEDECIN",
        "DOULEUR", "ENTRAÎNEMENT", "ENTRAINEMENT", "SÉANCE", "EXERCICES", "THYROÏDE",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _italianLexicon = new[]
    {
        "CIAO", "BUONGIORNO", "BUONASERA", "SALVE", "GRAZIE", "FAVORE", "PERCHÉ", "PERCHE",
        "QUANDO", "DOVE", "SONO", "MIEI", "MIE", "MIO", "TUO", "PUOI", "POTRESTI",
        "SPIEGARE", "CONTROLLARE", "VALUTARE", "ESAMI", "SANGUE", "VALORI", "RISULTATI",
        "MEDICO", "DOTTORE", "DOLORE", "ALLENAMENTO", "SCHEDA", "ESERCIZI", "RIPETIZIONI",
        "TIROIDE", "RENI", "FEGATO", "ANCHE", "QUESTO", "QUESTI",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _portugueseLexicon = new[]
    {
        "OLÁ", "OLA", "OBRIGADO", "OBRIGADA", "PORQUE", "QUANDO", "ONDE", "MEUS", "MINHAS",
        "MEU", "MINHA", "TENHO", "ESTOU", "VOCÊ", "VOCE", "PODE", "PODERIA", "AVALIAR",
        "VERIFICAR", "EXAMES", "SANGUE", "VALORES", "MÉDICO", "DOR", "TREINO", "TREINAMENTO",
        "EXERCÍCIOS", "EXERCICIOS", "REPETIÇÕES", "REPETICOES", "NÃO", "NAO", "TAMBÉM",
        "TIREOIDE", "RINS", "FÍGADO",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _englishLexicon = new[]
    {
        "THE", "MY", "YOUR", "OUR", "WHAT", "WHY", "HOW", "WHEN", "WHERE", "WHICH",
        "PLEASE", "THANK", "THANKS", "HELLO", "CAN", "COULD", "WOULD", "SHOULD",
        "CHECK", "REVIEW", "ANALYZE", "EXPLAIN", "SUMMARIZE", "TELL", "HELP", "SHOW",
        "WRITE", "BUILD", "BLOOD", "LAB", "LABS", "RESULTS", "REPORT", "KIDNEY", "LIVER",
        "THYROID", "WORKOUT", "ROUTINE", "TRAINING", "GOAL", "GOALS", "SETS", "REPS",
        "PAIN", "HAVE", "HAD", "HAS", "WITH", "WITHOUT", "FROM", "ABOUT", "AFTER",
        "BEFORE", "THESE", "THIS", "THOSE", "THAT", "ARE", "WERE", "DOES", "DID", "PER", "WEEK",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _czechLeakTermsInNonCzech = new[]
    {
        "ALKALICKA", "ALKALICKÁ", "FOSFATAZA", "FOSFATÁZA", "KREVNI", "KREVNÍ",
        "HODNOTA", "HODNOTY", "DOPORUCENI", "DOPORUČENÍ", "VYSLEDKY", "VÝSLEDKY",
        "LEKARE", "LÉKAŘE", "TRENINK", "TRÉNINK", "OPAKOVANI", "OPAKOVÁNÍ",
        "MRTVY", "MRTVÝ", "BILIRUBINU", "GLUKOZA", "GLUKÓZA", "KREATININU",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _czechStrictExclusiveLeakTerms = new[]
    {
        "ALKALICKÁ", "FOSFATÁZA", "KREVNÍ", "HODNOTY", "DOPORUČENÍ", "VÝSLEDKY",
        "LÉKAŘE", "TRÉNINK", "OPAKOVÁNÍ", "MRTVÝ", "GLUKÓZA",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _englishDriftStopWords = new[]
    {
        "THE", "WITH", "WITHOUT", "YOUR", "FROM", "SHOULD", "BECAUSE", "BETWEEN",
        "CONSULT", "PHYSICIAN", "ELEVATED", "NORMAL", "WORKOUT", "LOWER", "UPPER",
        "SETS", "REPS", "PATIENT", "LEVELS", "PLEASE", "DURING", "BEFORE", "AFTER",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _pureEnglishDriftWords = new[]
    {
        "THE", "YOUR", "WITH", "WITHOUT", "FROM", "SHOULD", "WOULD", "COULD",
        "BECAUSE", "BETWEEN", "THROUGH", "DURING", "BEFORE", "AFTER", "PLEASE",
        "PHYSICIAN", "WHETHER", "ALTHOUGH", "HOWEVER", "THEREFORE", "AGAINST",
        "EVALUATED", "PROVIDED", "DOES", "WHICH", "THESE", "THOSE",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _scientificLatinAllowlist = new[]
    {
        "TSH", "FT4", "FT3", "T4", "T3", "HBA1C", "ALT", "AST", "ALP", "GGT",
        "LDL", "HDL", "APOB", "LPA", "CRP", "HSCRP", "WBC", "RBC", "HB", "HGB",
        "HCT", "MCV", "MCH", "PLT", "ANC", "CK", "CPK", "LDH", "INR", "APTT",
        "EGFR", "CKDEPI", "SCHWARTZ", "FIB4", "BMI", "HOMAIR", "OGTT", "MODY",
        "GCK", "GCKMODY", "HNF1A", "HNF4A", "LADA", "T1DM", "T2DM", "GAD65",
        "IA2", "ZNT8", "TTG", "TTGIGA", "IGA", "IGG", "IGM", "IGE", "BAD", "BAM",
        "FGF19", "DOMS", "RPE", "RIR", "ACWR", "E1RM", "1RM", "RDL", "ROM",
        "LOINC", "RXCUI", "RXNORM", "UCUM", "PMID", "NBK", "FAERS", "USPSTF",
        "NICE", "ACSM", "NSCA", "WHO", "CDC", "AAP", "IOC", "FDA", "EMA", "KDIGO", "SAMD",
        "NSAID", "NSAIDS", "GI", "FAST", "DNA", "RNA", "PCR", "MRI", "CT", "ECG",
        "MMOL", "UMOL", "PMOL", "NMOL", "MG", "UG", "MCG", "NG", "PG", "KG", "LB",
        "DL", "ML", "UL", "KAT", "UKAT", "IU", "UIU", "MIU", "MEQ", "BPM", "MMHG",
        "MIN", "SEC", "CM", "PATIENT", "REDACTED", "ID", "CONTACT", "D3", "B12", "B6",
        "ADIME", "NCP", "PES", "MNT", "RDN", "REE", "TEE", "PAL", "FFM", "LBM", "ABW", "IBW",
        "CGM", "AGP", "TIR", "TBR", "TAR", "GMI", "EAG", "UACR", "IFCC", "NGSP", "CV",
        "SGLT2", "SGLT2I", "GLP1", "GLP1RA", "ACEI", "ARB", "MRA", "MAOI", "MAOIS", "CYP3A4",
        "FODMAP", "SCOFF", "KDIGO", "ADA", "ISSN", "ESPEN", "EFSA", "AHA", "NIH", "ODS", "GLIM",
        "KCAL", "KCL", "PO4", "TSAT", "STFR", "RAE", "CKD", "DKA", "HHS", "T1D", "T2D",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly string _defaultFallbackLocale;

    /// <summary>
    /// Initializes a new instance of the <see cref="LanguageMirroringService"/> class.
    /// </summary>
    /// <param name="defaultFallbackLocale">Default fallback locale when input contains zero script cues (defaults to <c>en</c>).</param>
    public LanguageMirroringService(string defaultFallbackLocale = EnglishLocale)
    {
        _defaultFallbackLocale = NormalizeLocale(defaultFallbackLocale);
    }

    /// <summary>
    /// Normalizes a BCP-47 / ISO-639 language tag (such as <c>ru-RU</c>, <c>cs-CZ</c>, <c>uk-UA</c>, <c>de-DE</c>, <c>pt_BR</c>, or <c>nl</c>)
    /// into its canonical lowercase primary language subtag without clamping non-<c>en</c>/<c>ru</c>/<c>cs</c> locales to <c>en</c>.
    /// </summary>
    /// <param name="languageTag">Raw language tag or <see langword="null"/>.</param>
    /// <returns>Normalized lowercase ISO-639 primary subtag (2..3 letters), defaulting to <c>en</c> when blank or malformed.</returns>
    public static string NormalizeLocale(string? languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag))
        {
            return EnglishLocale;
        }

        string trimmed = languageTag.Trim();
        if (_languageAliasMap.TryGetValue(trimmed, out string? fullAlias))
        {
            return fullAlias;
        }

        int sepIdx = trimmed.AsSpan().IndexOfAny('-', '_');
        string primary = sepIdx >= 0 ? trimmed[..sepIdx] : trimmed;
        if (_languageAliasMap.TryGetValue(primary, out string? primaryAlias))
        {
            return primaryAlias;
        }

        if (primary.Length is >= 2 and <= 3 && primary.All(char.IsAsciiLetter))
        {
            return ToAsciiLower(primary);
        }

        return EnglishLocale;
    }

    private static string ToAsciiLower(ReadOnlySpan<char> asciiLetters)
    {
        Span<char> buffer = stackalloc char[asciiLetters.Length];
        for (int i = 0; i < asciiLetters.Length; i++)
        {
            buffer[i] = (char)(asciiLetters[i] | 0x20);
        }

        return new string(buffer);
    }

    /// <summary>
    /// Attempts to detect an explicit user turn locale strictly from clear alphabetic natural-language cues in <paramref name="userMessageText"/>,
    /// returning <see langword="false"/> for blank, numeric-only, or unit-only inputs.
    /// </summary>
    /// <param name="userMessageText">User's active turn message text.</param>
    /// <param name="detectedLocale">Resolved canonical ISO-639 locale when <see langword="true"/>; otherwise <c>en</c>.</param>
    /// <param name="senderLanguageCode">Optional Telegram <c>language_code</c> or fallback ISO hint for disambiguating same-script languages.</param>
    /// <returns><see langword="true"/> when clear alphabetic language cues were found; otherwise, <see langword="false"/>.</returns>
    public static bool TryDetectExplicitTurnLocale(
        string? userMessageText,
        out string detectedLocale,
        string? senderLanguageCode = null)
    {
        detectedLocale = EnglishLocale;
        if (string.IsNullOrWhiteSpace(userMessageText))
        {
            return false;
        }

        string masked = MaskQuotedAndCodeTokens(userMessageText);
        string? normalizedSender = string.IsNullOrWhiteSpace(senderLanguageCode) ? null : NormalizeLocale(senderLanguageCode);
        ScriptCounts counts = AnalyzeScripts(masked);

        if (counts.CyrillicLetters >= 3 || (counts.CyrillicLetters >= 2 && counts.CyrillicLetters >= counts.LatinLetters))
        {
            detectedLocale = ResolveCyrillicLocale(masked, counts, normalizedSender);
            return true;
        }

        if (TryDetectOtherScriptLocale(counts, normalizedSender, out string otherScriptLocale))
        {
            detectedLocale = otherScriptLocale;
            return true;
        }

        return counts.LatinLetters > 0 && TryResolveExplicitLatinLocale(masked, counts.LatinLetters, normalizedSender, out detectedLocale);
    }

    /// <summary>
    /// Deterministically detects the user's turn locale strictly from the user's message text (and <paramref name="fallbackLocale"/> when neutral),
    /// masking quoted lab analyte codes and filenames so foreign PDF labels never hijack response language.
    /// </summary>
    /// <param name="userMessageText">User's active turn message text.</param>
    /// <param name="fallbackLocale">Optional fallback locale override when the message contains no explicit cues.</param>
    /// <returns>The resolved lowercase primary locale subtag.</returns>
    public string DetectUserTurnLocale(string? userMessageText, string? fallbackLocale = null)
    {
        string normalizedFallback = string.IsNullOrWhiteSpace(fallbackLocale)
            ? _defaultFallbackLocale
            : NormalizeLocale(fallbackLocale);
        if (string.IsNullOrWhiteSpace(userMessageText))
        {
            return normalizedFallback;
        }

        if (TryDetectExplicitTurnLocale(userMessageText, out string explicitLocale, normalizedFallback))
        {
            return explicitLocale;
        }

        string masked = MaskQuotedAndCodeTokens(userMessageText);
        int naturalWords = CountNaturalMultiCharWords(masked);
        if (naturalWords >= 2 && !IsLatinLocale(normalizedFallback))
        {
            return EnglishLocale;
        }

        return normalizedFallback;
    }

    /// <summary>
    /// Verifies that a single user-facing prose field matches <paramref name="expectedLocale"/> without unrequested language drift.
    /// </summary>
    /// <param name="prose">Generated user-facing statement, question, title, or disclaimer.</param>
    /// <param name="expectedLocale">Expected normalized locale tag.</param>
    /// <returns>A deterministic <see cref="LanguageVerificationResult"/>.</returns>
    public LanguageVerificationResult VerifyProseMatchesLocale(string? prose, string? expectedLocale)
    {
        string target = string.IsNullOrWhiteSpace(expectedLocale) ? _defaultFallbackLocale : NormalizeLocale(expectedLocale);
        if (string.IsNullOrWhiteSpace(prose))
        {
            return new LanguageVerificationResult(true, target);
        }

        string sanitized = StripNeutralTokens(prose);
        return target switch
        {
            RussianLocale => VerifyRussianProse(sanitized),
            CzechLocale => VerifyCzechProse(sanitized),
            EnglishLocale => VerifyEnglishProse(sanitized),
            UkrainianLocale => VerifyUkrainianProse(sanitized),
            _ when IsCyrillicLocale(target) => VerifyGenericCyrillicProse(sanitized, target),
            _ when IsLatinLocale(target) => VerifyNonEnglishLatinProse(sanitized, target),
            _ => VerifyNonLatinOtherLocaleProse(sanitized, target),
        };
    }

    /// <summary>
    /// Verifies that every user-facing field of a <see cref="GroundedClinicalAdviceDto"/> complies with <paramref name="expectedLocale"/>.
    /// </summary>
    /// <param name="advice">Candidate structured clinical advice DTO.</param>
    /// <param name="expectedLocale">Detected user turn locale.</param>
    /// <returns>A deterministic <see cref="LanguageVerificationResult"/>.</returns>
    public LanguageVerificationResult VerifyClinicalAdviceLocale(GroundedClinicalAdviceDto advice, string expectedLocale)
    {
        ArgumentNullException.ThrowIfNull(advice);
        string target = NormalizeLocale(expectedLocale);

        if (!string.Equals(NormalizeLocale(advice.DetectedLocale), target, StringComparison.Ordinal))
        {
            return new LanguageVerificationResult(
                false,
                target,
                "LOCALE_TAG_MISMATCH",
                string.Create(CultureInfo.InvariantCulture, $"GroundedClinicalAdviceDto.DetectedLocale '{advice.DetectedLocale}' does not match user turn locale '{target}'."));
        }

        foreach ((string fieldName, string? value) in EnumerateClinicalProseFields(advice))
        {
            if (IsAllowedFallbackSafetyTemplate(fieldName, value, target))
            {
                continue;
            }

            LanguageVerificationResult check = VerifyProseMatchesLocale(value, target);
            if (!check.IsCompliant)
            {
                return check with
                {
                    DiagnosticMessage = $"{fieldName}: {check.DiagnosticMessage}",
                };
            }
        }

        return new LanguageVerificationResult(true, target);
    }

    /// <summary>
    /// Verifies that every user-facing field of a <see cref="TrainingRoutineProposalDto"/> complies with <paramref name="expectedLocale"/>.
    /// </summary>
    /// <param name="proposal">Candidate Personal Trainer routine proposal DTO.</param>
    /// <param name="expectedLocale">Detected user turn locale.</param>
    /// <returns>A deterministic <see cref="LanguageVerificationResult"/>.</returns>
    public LanguageVerificationResult VerifyTrainerProposalLocale(TrainingRoutineProposalDto proposal, string expectedLocale)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        string target = NormalizeLocale(expectedLocale);

        if (!string.Equals(NormalizeLocale(proposal.UserLanguageTag), target, StringComparison.Ordinal))
        {
            return new LanguageVerificationResult(
                false,
                target,
                "LOCALE_TAG_MISMATCH",
                string.Create(CultureInfo.InvariantCulture, $"TrainingRoutineProposalDto.UserLanguageTag '{proposal.UserLanguageTag}' does not match user turn locale '{target}'."));
        }

        foreach ((string fieldName, string? value) in EnumerateTrainerProseFields(proposal))
        {
            if (IsAllowedFallbackSafetyTemplate(fieldName, value, target))
            {
                continue;
            }

            LanguageVerificationResult check = VerifyProseMatchesLocale(value, target);
            if (!check.IsCompliant)
            {
                return check with
                {
                    DiagnosticMessage = $"{fieldName}: {check.DiagnosticMessage}",
                };
            }
        }

        return new LanguageVerificationResult(true, target);
    }

    internal static bool IsAllowedFallbackSafetyTemplate(string fieldName, string? value, string targetLocale)
    {
        if (string.IsNullOrWhiteSpace(value) || SafetyDisclaimers.HasLocalizedCatalog(targetLocale))
        {
            return false;
        }

        return fieldName switch
        {
            "DisclaimerText" =>
                string.Equals(value, SafetyDisclaimers.GetClinicalDisclaimer(targetLocale, isPediatric: false), StringComparison.Ordinal)
                || string.Equals(value, SafetyDisclaimers.GetClinicalDisclaimer(targetLocale, isPediatric: true), StringComparison.Ordinal)
                || string.Equals(value, SafetyDisclaimers.GetPersonalTrainerDisclaimer(targetLocale, isPediatric: false), StringComparison.Ordinal)
                || string.Equals(value, SafetyDisclaimers.GetPersonalTrainerDisclaimer(targetLocale, isPediatric: true), StringComparison.Ordinal),
            "EmergencyEscalationBanner" =>
                string.Equals(value, SafetyDisclaimers.GetEmergencyClinicalBanner(targetLocale, null), StringComparison.Ordinal)
                || string.Equals(value, SafetyDisclaimers.GetEmergencyClinicalBanner(targetLocale, ["TRIGGER"]), StringComparison.Ordinal),
            "ExertionalRedFlagEscalationMessage" =>
                string.Equals(value, SafetyDisclaimers.GetExertionalStopBanner(targetLocale, null), StringComparison.Ordinal),
            _ => false,
        };
    }

    private static bool IsCyrillicLocale(string normalizedLocale) =>
        _cyrillicLocales.Contains(normalizedLocale);

    private static bool IsLatinLocale(string normalizedLocale) =>
        !_cyrillicLocales.Contains(normalizedLocale) && !_nonLatinNonCyrillicLocales.Contains(normalizedLocale);

    private static string ResolveCyrillicLocale(string masked, ScriptCounts counts, string? normalizedSender)
    {
        int ukHits = CountLexiconHits(masked, _ukrainianLexicon);
        int ruHits = CountLexiconHits(masked, _russianLexicon);

        if (counts.UkrainianSpecificChars > 0 || (ukHits > ruHits && counts.RussianSpecificChars == 0))
        {
            return UkrainianLocale;
        }

        if (counts.RussianSpecificChars > 0 || ruHits > 0)
        {
            return RussianLocale;
        }

        if (normalizedSender is not null
            && (IsCyrillicLocale(normalizedSender) || string.Equals(normalizedSender, "sr", StringComparison.Ordinal)))
        {
            return normalizedSender;
        }

        return RussianLocale;
    }

    private static bool TryDetectOtherScriptLocale(ScriptCounts counts, string? normalizedSender, out string locale)
    {
        locale = EnglishLocale;
        if (counts.HangulChars >= 2 && counts.HangulChars >= counts.LatinLetters)
        {
            locale = "ko";
            return true;
        }

        if (counts.KanaChars >= 2 && counts.KanaChars >= counts.LatinLetters)
        {
            locale = "ja";
            return true;
        }

        if (counts.HanChars >= 2 && counts.HanChars >= counts.LatinLetters)
        {
            locale = string.Equals(normalizedSender, "ja", StringComparison.Ordinal) ? "ja" : "zh";
            return true;
        }

        if (counts.ArabicChars >= 3 && counts.ArabicChars >= counts.LatinLetters)
        {
            locale = normalizedSender is "fa" or "ur" ? normalizedSender : "ar";
            return true;
        }

        if (counts.HebrewChars >= 3 && counts.HebrewChars >= counts.LatinLetters)
        {
            locale = "he";
            return true;
        }

        if (counts.GreekChars >= 3 && counts.GreekChars >= counts.LatinLetters)
        {
            locale = "el";
            return true;
        }

        return false;
    }

    private static bool TryResolveExplicitLatinLocale(
        string masked,
        int latinLetters,
        string? normalizedSender,
        out string detectedLocale)
    {
        detectedLocale = EnglishLocale;
        int naturalMultiCharWords = CountNaturalMultiCharWords(masked);
        if (naturalMultiCharWords == 0)
        {
            return false;
        }

        (string bestLocale, int bestScore, int runnerUpScore) = ScoreLatinLanguages(masked, normalizedSender);
        if (bestScore >= 3 && bestScore > runnerUpScore)
        {
            detectedLocale = bestLocale;
            return true;
        }

        if (string.Equals(bestLocale, CzechLocale, StringComparison.Ordinal) && bestScore >= 2 && runnerUpScore == 0 && latinLetters <= 24)
        {
            detectedLocale = CzechLocale;
            return true;
        }

        if (bestScore >= 2 && bestScore > runnerUpScore && string.Equals(bestLocale, normalizedSender, StringComparison.Ordinal))
        {
            detectedLocale = bestLocale;
            return true;
        }

        if (string.Equals(bestLocale, EnglishLocale, StringComparison.Ordinal)
            && bestScore >= 2
            && runnerUpScore == 0
            && naturalMultiCharWords >= 2
            && !HasNonAsciiLetters(masked))
        {
            detectedLocale = EnglishLocale;
            return true;
        }

        if (bestScore == 0
            && naturalMultiCharWords >= 2
            && normalizedSender is not null
            && !string.Equals(normalizedSender, EnglishLocale, StringComparison.Ordinal)
            && IsLatinLocale(normalizedSender))
        {
            detectedLocale = normalizedSender;
            return true;
        }

        return false;
    }

    private static (string BestLocale, int BestScore, int RunnerUpScore) ScoreLatinLanguages(
        string masked,
        string? normalizedSender)
    {
        Span<int> wordScores = stackalloc int[8];
        AccumulateLatinWordLexiconScores(masked, wordScores);

        Span<(string Locale, int Score)> candidates =
        [
            (CzechLocale, 3 * CountCharSet(masked, _czechExclusiveChars) + 2 * CountCharSet(masked, _czechCaronChars) + wordScores[0]),
            (PolishLocale, 3 * CountCharSet(masked, _polishExclusiveChars) + CountPair(masked, 'ó', 'Ó') + wordScores[1]),
            (GermanLocale, 4 * CountPair(masked, 'ß', 'ẞ') + 2 * CountCharSet(masked, _germanUmlautChars) + wordScores[2]),
            (SpanishLocale, 4 * CountCharSet(masked, _spanishExclusiveChars) + wordScores[3]),
            (FrenchLocale, 4 * CountCharSet(masked, _frenchLigatureChars) + 2 * CountCharSet(masked, _frenchCedillaCircumflexChars) + CountCharSet(masked, _graveAccentChars) + wordScores[4]),
            (ItalianLocale, 2 * CountCharSet(masked, _italianGraveChars) + CountCharSet(masked, _graveAccentChars) + wordScores[5]),
            (PortugueseLocale, 4 * CountCharSet(masked, _portugueseTildeChars) + 2 * CountCharSet(masked, _portugueseCircumflexCedillaChars) + wordScores[6]),
            (EnglishLocale, wordScores[7]),
        ];

        string bestLocale = EnglishLocale;
        int bestScore = 0;
        int runnerUpScore = 0;
        foreach ((string locale, int score) in candidates)
        {
            if (score > bestScore)
            {
                runnerUpScore = bestScore;
                bestScore = score;
                bestLocale = locale;
            }
            else if (score > runnerUpScore)
            {
                runnerUpScore = score;
            }
        }

        if (bestScore == 0 && CountCharSet(masked, _acuteVowelChars) > 0)
        {
            string acuteFallback = normalizedSender is SpanishLocale or PortugueseLocale or FrenchLocale or ItalianLocale or "sk" or "hu"
                ? normalizedSender
                : CzechLocale;
            return (acuteFallback, 3, 0);
        }

        return (bestLocale, bestScore, runnerUpScore);
    }

    private static void AccumulateLatinWordLexiconScores(string masked, Span<int> wordScores)
    {
        ReadOnlySpan<char> span = masked.AsSpan();
        var csLookup = _czechLexicon.GetAlternateLookup<ReadOnlySpan<char>>();
        var plLookup = _polishLexicon.GetAlternateLookup<ReadOnlySpan<char>>();
        var deLookup = _germanLexicon.GetAlternateLookup<ReadOnlySpan<char>>();
        var esLookup = _spanishLexicon.GetAlternateLookup<ReadOnlySpan<char>>();
        var frLookup = _frenchLexicon.GetAlternateLookup<ReadOnlySpan<char>>();
        var itLookup = _italianLexicon.GetAlternateLookup<ReadOnlySpan<char>>();
        var ptLookup = _portugueseLexicon.GetAlternateLookup<ReadOnlySpan<char>>();
        var enLookup = _englishLexicon.GetAlternateLookup<ReadOnlySpan<char>>();

        foreach (ValueMatch match in WordTokenRegex().EnumerateMatches(span))
        {
            ReadOnlySpan<char> token = span.Slice(match.Index, match.Length);
            wordScores[0] += csLookup.Contains(token) ? 2 : 0;
            wordScores[1] += plLookup.Contains(token) ? 2 : 0;
            wordScores[2] += deLookup.Contains(token) ? 2 : 0;
            wordScores[3] += esLookup.Contains(token) ? 2 : 0;
            wordScores[4] += frLookup.Contains(token) ? 2 : 0;
            wordScores[5] += itLookup.Contains(token) ? 2 : 0;
            wordScores[6] += ptLookup.Contains(token) ? 2 : 0;
            wordScores[7] += enLookup.Contains(token) ? 2 : 0;
        }
    }

    private static IEnumerable<(string Field, string? Text)> EnumerateClinicalProseFields(GroundedClinicalAdviceDto advice)
    {
        yield return ("EmergencyEscalationBanner", advice.EmergencyEscalationBanner);
        yield return ("DisclaimerText", advice.DisclaimerText);

        if (advice.PremiseEvaluation is not null)
        {
            yield return ("PremiseEvaluation.RestatedPremiseLocalized", advice.PremiseEvaluation.RestatedPremiseLocalized);
            yield return ("PremiseEvaluation.ExplanationLocalized", advice.PremiseEvaluation.ExplanationLocalized);
        }

        for (int i = 0; i < advice.Claims.Count; i++)
        {
            yield return ($"Claims[{i}].Statement", advice.Claims[i].Statement);
        }

        for (int i = 0; i < advice.ClarifyingQuestions.Count; i++)
        {
            yield return ($"ClarifyingQuestions[{i}]", advice.ClarifyingQuestions[i]);
        }

        if (advice.RequestedCharts is not null)
        {
            for (int i = 0; i < advice.RequestedCharts.Count; i++)
            {
                ClinicalChartRequestDto chart = advice.RequestedCharts[i];
                yield return ($"RequestedCharts[{i}].TitleLocalized", chart.TitleLocalized);
                yield return ($"RequestedCharts[{i}].XAxisLabelLocalized", chart.XAxisLabelLocalized);
                yield return ($"RequestedCharts[{i}].YAxisLabelLocalized", chart.YAxisLabelLocalized);
            }
        }

        if (advice.SpecialistReferrals is not null)
        {
            for (int i = 0; i < advice.SpecialistReferrals.Count; i++)
            {
                SpecialistReferralDto referral = advice.SpecialistReferrals[i];
                yield return ($"SpecialistReferrals[{i}].ReferralReasonLocalized", referral.ReferralReasonLocalized);
            }
        }
    }

    private static IEnumerable<(string Field, string? Text)> EnumerateTrainerProseFields(TrainingRoutineProposalDto proposal)
    {
        yield return ("Title", proposal.Title);
        yield return ("ExertionalRedFlagEscalationMessage", proposal.ExertionalRedFlagEscalationMessage);

        for (int i = 0; i < proposal.AppliedMedicalConstraintNotes.Count; i++)
        {
            yield return ($"AppliedMedicalConstraintNotes[{i}]", proposal.AppliedMedicalConstraintNotes[i]);
        }

        for (int d = 0; d < proposal.WorkoutDays.Count; d++)
        {
            PrescribedWorkoutDayDto day = proposal.WorkoutDays[d];
            yield return ($"WorkoutDays[{d}].DayTitleLocalized", day.DayTitleLocalized);
            for (int e = 0; e < day.Exercises.Count; e++)
            {
                PrescribedExerciseDto ex = day.Exercises[e];
                yield return ($"WorkoutDays[{d}].Exercises[{e}].LocalizedDisplayName", ex.LocalizedDisplayName);
                yield return ($"WorkoutDays[{d}].Exercises[{e}].CoachingAndSafetyCueLocalized", ex.CoachingAndSafetyCueLocalized);
            }
        }
    }

    private static LanguageVerificationResult VerifyRussianProse(string sanitized)
    {
        CountScriptsAndDiacritics(sanitized, out int cyrillicLetters, out int czechDiacritics, out _);
        if (czechDiacritics > 0 || CountLexiconHits(sanitized, _czechLeakTermsInNonCzech) > 0)
        {
            return new LanguageVerificationResult(
                false,
                RussianLocale,
                "CZECH_LEAK_IN_RUSSIAN_OUTPUT",
                "Detected untranslated Czech laboratory or coaching terminology inside a Russian ('ru') response.");
        }

        int nonScientificLatinWords = CountUnapprovedLatinWords(sanitized);
        if (cyrillicLetters == 0 && nonScientificLatinWords > 0)
        {
            return new LanguageVerificationResult(
                false,
                RussianLocale,
                "NON_RUSSIAN_SCRIPT_OUTPUT",
                "Expected Russian ('ru') Cyrillic prose, but output contained only Latin text.");
        }

        if (nonScientificLatinWords >= 5 && nonScientificLatinWords * 2 > CountCyrillicWords(sanitized))
        {
            return new LanguageVerificationResult(
                false,
                RussianLocale,
                "LATIN_PROSE_DRIFT_IN_RUSSIAN_OUTPUT",
                "Detected unrequested English/Latin prose drift inside a Russian ('ru') response.");
        }

        return new LanguageVerificationResult(true, RussianLocale);
    }

    private static LanguageVerificationResult VerifyUkrainianProse(string sanitized)
    {
        CountScriptsAndDiacritics(sanitized, out int cyrillicLetters, out int czechDiacritics, out _);
        if (czechDiacritics > 0 || CountLexiconHits(sanitized, _czechLeakTermsInNonCzech) > 0)
        {
            return new LanguageVerificationResult(
                false,
                UkrainianLocale,
                "CZECH_LEAK_IN_UKRAINIAN_OUTPUT",
                "Detected untranslated Czech laboratory or coaching terminology inside a Ukrainian ('uk') response.");
        }

        int nonScientificLatinWords = CountUnapprovedLatinWords(sanitized);
        if (cyrillicLetters == 0 && nonScientificLatinWords > 0)
        {
            return new LanguageVerificationResult(
                false,
                UkrainianLocale,
                "NON_UKRAINIAN_SCRIPT_OUTPUT",
                "Expected Ukrainian ('uk') Cyrillic prose, but output contained only Latin text.");
        }

        if (CountCharSet(sanitized, _russianOnlyCyrillicChars) > 0)
        {
            return new LanguageVerificationResult(
                false,
                UkrainianLocale,
                "RUSSIAN_DRIFT_IN_UKRAINIAN_OUTPUT",
                "Detected Russian-only Cyrillic characters inside a Ukrainian ('uk') response.");
        }

        if (nonScientificLatinWords >= 5 && nonScientificLatinWords * 2 > CountCyrillicWords(sanitized))
        {
            return new LanguageVerificationResult(
                false,
                UkrainianLocale,
                "LATIN_PROSE_DRIFT_IN_UKRAINIAN_OUTPUT",
                "Detected unrequested English/Latin prose drift inside a Ukrainian ('uk') response.");
        }

        return new LanguageVerificationResult(true, UkrainianLocale);
    }

    private static LanguageVerificationResult VerifyGenericCyrillicProse(string sanitized, string targetLocale)
    {
        CountScriptsAndDiacritics(sanitized, out int cyrillicLetters, out _, out _);
        int nonScientificLatinWords = CountUnapprovedLatinWords(sanitized);
        if (cyrillicLetters == 0 && nonScientificLatinWords > 0)
        {
            return new LanguageVerificationResult(
                false,
                targetLocale,
                "NON_CYRILLIC_SCRIPT_OUTPUT",
                $"Expected Cyrillic prose for locale '{targetLocale}', but output contained only Latin text.");
        }

        if (nonScientificLatinWords >= 5 && nonScientificLatinWords * 2 > CountCyrillicWords(sanitized))
        {
            return new LanguageVerificationResult(
                false,
                targetLocale,
                "ENGLISH_DRIFT_IN_LOCALIZED_OUTPUT",
                $"Detected unrequested English/Latin prose drift inside a '{targetLocale}' response.");
        }

        return new LanguageVerificationResult(true, targetLocale);
    }

    private static LanguageVerificationResult VerifyCzechProse(string sanitized)
    {
        CountScriptsAndDiacritics(sanitized, out int cyrillicLetters, out int czechDiacritics, out _);
        if (cyrillicLetters > 0)
        {
            return new LanguageVerificationResult(
                false,
                CzechLocale,
                "CYRILLIC_LEAK_IN_CZECH_OUTPUT",
                "Detected Cyrillic script characters inside a Czech ('cs') response.");
        }

        int englishDriftHits = CountLexiconHits(sanitized, _englishDriftStopWords);
        int czechWordHits = CountLexiconHits(sanitized, _czechLexicon);
        int totalWords = CountAllWords(sanitized);

        if (englishDriftHits >= 3 && czechDiacritics == 0 && czechWordHits == 0)
        {
            return new LanguageVerificationResult(
                false,
                CzechLocale,
                "ENGLISH_DRIFT_IN_CZECH_OUTPUT",
                "Expected Czech ('cs') prose, but detected unlocalized English phrasing.");
        }

        if (totalWords >= 6 && czechDiacritics == 0 && czechWordHits == 0 && englishDriftHits >= 1)
        {
            return new LanguageVerificationResult(
                false,
                CzechLocale,
                "UNLOCALIZED_CZECH_OUTPUT",
                "Multi-word output lacked Czech lexical/diacritic markers and drifted into English.");
        }

        return new LanguageVerificationResult(true, CzechLocale);
    }

    private static LanguageVerificationResult VerifyEnglishProse(string sanitized)
    {
        CountScriptsAndDiacritics(sanitized, out int cyrillicLetters, out int czechDiacritics, out _);
        if (cyrillicLetters > 0)
        {
            return new LanguageVerificationResult(
                false,
                EnglishLocale,
                "CYRILLIC_LEAK_IN_ENGLISH_OUTPUT",
                "Detected Cyrillic script characters inside an English ('en') response.");
        }

        if (czechDiacritics > 0 || CountLexiconHits(sanitized, _czechLeakTermsInNonCzech) > 0)
        {
            return new LanguageVerificationResult(
                false,
                EnglishLocale,
                "CZECH_LEAK_IN_ENGLISH_OUTPUT",
                "Detected untranslated Czech diacritics or laboratory terminology inside an English ('en') response.");
        }

        return new LanguageVerificationResult(true, EnglishLocale);
    }

    private static LanguageVerificationResult VerifyNonEnglishLatinProse(string sanitized, string targetLocale)
    {
        CountScriptsAndDiacritics(sanitized, out int cyrillicLetters, out _, out _);
        if (cyrillicLetters > 0 && !string.Equals(targetLocale, "sr", StringComparison.Ordinal))
        {
            return new LanguageVerificationResult(
                false,
                targetLocale,
                "CYRILLIC_LEAK_IN_LATIN_OUTPUT",
                $"Detected Cyrillic script characters inside a '{targetLocale}' response.");
        }

        if (!string.Equals(targetLocale, "sk", StringComparison.Ordinal)
            && (CountCharSet(sanitized, _czechExclusiveChars) > 0 || CountLexiconHits(sanitized, _czechStrictExclusiveLeakTerms) > 0))
        {
            return new LanguageVerificationResult(
                false,
                targetLocale,
                "CZECH_LEAK_IN_LOCALIZED_OUTPUT",
                $"Detected untranslated Czech laboratory terminology inside a '{targetLocale}' response.");
        }

        int totalWords = CountAllWords(sanitized);
        int pureEnglishHits = CountLexiconHits(sanitized, _pureEnglishDriftWords);
        if ((totalWords >= 6 && pureEnglishHits >= 2) || pureEnglishHits >= 3)
        {
            return new LanguageVerificationResult(
                false,
                targetLocale,
                "ENGLISH_DRIFT_IN_LOCALIZED_OUTPUT",
                $"Expected '{targetLocale}' prose, but detected unlocalized English phrasing.");
        }

        return new LanguageVerificationResult(true, targetLocale);
    }

    private static LanguageVerificationResult VerifyNonLatinOtherLocaleProse(string sanitized, string targetLocale)
    {
        CountScriptsAndDiacritics(sanitized, out int cyrillicLetters, out _, out _);
        if (cyrillicLetters > 0)
        {
            return new LanguageVerificationResult(
                false,
                targetLocale,
                "CYRILLIC_LEAK_IN_LOCALIZED_OUTPUT",
                $"Detected Cyrillic script characters inside a '{targetLocale}' response.");
        }

        int pureEnglishHits = CountLexiconHits(sanitized, _pureEnglishDriftWords);
        if (pureEnglishHits >= 2)
        {
            return new LanguageVerificationResult(
                false,
                targetLocale,
                "ENGLISH_DRIFT_IN_LOCALIZED_OUTPUT",
                $"Expected '{targetLocale}' prose, but detected unlocalized English phrasing.");
        }

        return new LanguageVerificationResult(true, targetLocale);
    }

    private static string MaskQuotedAndCodeTokens(string rawText)
    {
        string step1 = QuotedSpanRegex().Replace(rawText, " ");
        string step2 = UrlOrHandleSpanRegex().Replace(step1, " ");
        string step3 = LabPrefixTokenRegex().Replace(step2, " ");
        return FilenameSpanRegex().Replace(step3, " ");
    }

    private static string StripNeutralTokens(string text)
    {
        string step1 = NeutralTokenRegex().Replace(text, " ");
        return LabPrefixTokenRegex().Replace(step1, " ");
    }

    private static ScriptCounts AnalyzeScripts(string text)
    {
        int cyrillic = 0;
        int ukSpecific = 0;
        int ruSpecific = 0;
        int latin = 0;
        int hangul = 0;
        int kana = 0;
        int han = 0;
        int arabic = 0;
        int hebrew = 0;
        int greek = 0;

        foreach (char ch in text)
        {
            ClassifyScriptChar(
                ch,
                ref cyrillic,
                ref ukSpecific,
                ref ruSpecific,
                ref latin,
                ref hangul,
                ref kana,
                ref han,
                ref arabic,
                ref hebrew,
                ref greek);
        }

        return new ScriptCounts(cyrillic, ukSpecific, ruSpecific, latin, hangul, kana, han, arabic, hebrew, greek);
    }

    private static void ClassifyScriptChar(
        char ch,
        ref int cyrillic,
        ref int ukSpecific,
        ref int ruSpecific,
        ref int latin,
        ref int hangul,
        ref int kana,
        ref int han,
        ref int arabic,
        ref int hebrew,
        ref int greek)
    {
        if (ch is >= '\u0400' and <= '\u04FF')
        {
            cyrillic++;
            if (_ukrainianCyrillicChars.Contains(ch))
            {
                ukSpecific++;
            }
            else if (_russianOnlyCyrillicChars.Contains(ch))
            {
                ruSpecific++;
            }
        }
        else if (char.IsAsciiLetter(ch) || ch is (>= '\u00C0' and <= '\u024F') or (>= '\u1E00' and <= '\u1EFF'))
        {
            latin++;
        }
        else if (ch is (>= '\uAC00' and <= '\uD7AF') or (>= '\u1100' and <= '\u11FF'))
        {
            hangul++;
        }
        else if (ch is >= '\u3040' and <= '\u30FF')
        {
            kana++;
        }
        else if (ch is >= '\u4E00' and <= '\u9FFF')
        {
            han++;
        }
        else if (ch is >= '\u0600' and <= '\u06FF')
        {
            arabic++;
        }
        else if (ch is >= '\u0590' and <= '\u05FF')
        {
            hebrew++;
        }
        else if (ch is >= '\u0370' and <= '\u03FF')
        {
            greek++;
        }
    }

    private static void CountScriptsAndDiacritics(
        string text,
        out int cyrillicLetters,
        out int czechDiacritics,
        out int latinLetters)
    {
        cyrillicLetters = 0;
        czechDiacritics = 0;
        latinLetters = 0;

        foreach (char ch in text)
        {
            if (ch is >= '\u0400' and <= '\u04FF')
            {
                cyrillicLetters++;
            }
            else if (_czechDiacritics.Contains(ch))
            {
                czechDiacritics++;
                latinLetters++;
            }
            else if (char.IsAsciiLetter(ch))
            {
                latinLetters++;
            }
        }
    }

    private static int CountCharSet(string text, FrozenSet<char> chars) =>
        text.Count(chars.Contains);

    private static int CountPair(string text, char lower, char upper) =>
        text.Count(ch => ch == lower || ch == upper);

    private static bool HasNonAsciiLetters(string text) =>
        text.Any(static ch => !char.IsAscii(ch) && char.IsLetter(ch));

    private static int CountNaturalMultiCharWords(string text) =>
        WordTokenRegex().Matches(text)
            .Select(static match => match.Value)
            .Count(static word => word.Length >= 2 && !_scientificLatinAllowlist.Contains(word));

    private static int CountLexiconHits(string text, FrozenSet<string> lexicon) =>
        WordTokenRegex().Matches(text).Count(match => lexicon.Contains(match.Value));

    private static int CountUnapprovedLatinWords(string text) =>
        LatinWordTokenRegex().Matches(text)
            .Select(static match => match.Value.Replace("-", string.Empty, StringComparison.Ordinal))
            .Count(static normalized => normalized.Length > 2 && !_scientificLatinAllowlist.Contains(normalized));

    private static int CountCyrillicWords(string text) => CyrillicWordTokenRegex().Count(text);

    private static int CountAllWords(string text) => WordTokenRegex().Count(text);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ScriptCounts(
        int CyrillicLetters,
        int UkrainianSpecificChars,
        int RussianSpecificChars,
        int LatinLetters,
        int HangulChars,
        int KanaChars,
        int HanChars,
        int ArabicChars,
        int HebrewChars,
        int GreekChars);

    [GeneratedRegex(@"(?:""[^""]{1,80}""|«[^»]{1,80}»|„[^“”]{1,80}[“”]|`[^`]{1,80}`)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex QuotedSpanRegex();

    [GeneratedRegex(@"(?:https?://\S+|@[A-Za-z0-9_]{2,64})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex UrlOrHandleSpanRegex();

    [GeneratedRegex(@"\b(?:S|P|B|U|KO|MO|F)_[A-Za-z\u00C0-\u017F0-9_-]+(?:\s+[A-Za-z\u00C0-\u017F0-9_-]+)?", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LabPrefixTokenRegex();

    [GeneratedRegex(@"\b[\p{L}\p{N}_.-]+\.(?:pdf|png|jpg|jpeg)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex FilenameSpanRegex();

    [GeneratedRegex(@"(?:\[(?:PATIENT|REDACTED_ID|REDACTED_CONTACT|REDACTED_DOB)\]|\bPediatric\s*\(<18y\)|\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b|\b\d{1,7}-\d\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex NeutralTokenRegex();

    [GeneratedRegex(@"[\p{L}]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex WordTokenRegex();

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9-]*", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LatinWordTokenRegex();

    [GeneratedRegex(@"[\p{IsCyrillic}]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex CyrillicWordTokenRegex();
}
