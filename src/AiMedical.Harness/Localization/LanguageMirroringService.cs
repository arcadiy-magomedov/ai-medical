using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Training;

namespace AiMedical.Harness.Localization;

/// <summary>
/// Deterministic script and lexical locale detector (<c>ru</c>, <c>cs</c>, <c>en</c>; fallback <c>en</c>) and
/// ADR-005 output language-purity verifier inspecting user message text (never uploaded PDF languages) and
/// blocking unrequested cross-lingual drift across clinical claims, questions, workout titles, and disclaimers.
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

    private static readonly FrozenSet<char> _czechDiacritics = new[]
    {
        'ě', 'š', 'č', 'ř', 'ž', 'ý', 'á', 'í', 'é', 'ú', 'ů', 'ď', 'ť', 'ň',
        'Ě', 'Š', 'Č', 'Ř', 'Ž', 'Ý', 'Á', 'Í', 'É', 'Ú', 'Ů', 'Ď', 'Ť', 'Ň',
    }.ToFrozenSet();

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

    private static readonly FrozenSet<string> _czechLeakTermsInNonCzech = new[]
    {
        "ALKALICKA", "ALKALICKÁ", "FOSFATAZA", "FOSFATÁZA", "KREVNI", "KREVNÍ",
        "HODNOTA", "HODNOTY", "DOPORUCENI", "DOPORUČENÍ", "VYSLEDKY", "VÝSLEDKY",
        "LEKARE", "LÉKAŘE", "TRENINK", "TRÉNINK", "OPAKOVANI", "OPAKOVÁNÍ",
        "MRTVY", "MRTVÝ", "BILIRUBINU", "GLUKOZA", "GLUKÓZA", "KREATININU",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _englishDriftStopWords = new[]
    {
        "THE", "WITH", "WITHOUT", "YOUR", "FROM", "SHOULD", "BECAUSE", "BETWEEN",
        "CONSULT", "PHYSICIAN", "ELEVATED", "NORMAL", "WORKOUT", "LOWER", "UPPER",
        "SETS", "REPS", "PATIENT", "LEVELS", "PLEASE", "DURING", "BEFORE", "AFTER",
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
        "NICE", "ACSM", "NSCA", "WHO", "CDC", "AAP", "IOC", "FDA", "EMA",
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
    /// Normalizes a BCP-47 language tag (such as <c>ru-RU</c>, <c>cs-CZ</c>, or <c>en-US</c>) into one of <c>ru</c>, <c>cs</c>, or <c>en</c>.
    /// </summary>
    /// <param name="languageTag">Raw language tag or <see langword="null"/>.</param>
    /// <returns>Normalized two-letter locale (<c>ru</c>, <c>cs</c>, or <c>en</c>).</returns>
    public static string NormalizeLocale(string? languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag))
        {
            return EnglishLocale;
        }

        string trimmed = languageTag.Trim();
        if (trimmed.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
        {
            return RussianLocale;
        }

        if (trimmed.StartsWith("cs", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("cz", StringComparison.OrdinalIgnoreCase))
        {
            return CzechLocale;
        }

        return EnglishLocale;
    }

    /// <summary>
    /// Deterministically detects the user's turn locale (<c>ru</c>, <c>cs</c>, or <c>en</c>) strictly from the user's message text,
    /// masking quoted lab analyte codes and filenames so foreign PDF labels never hijack response language.
    /// </summary>
    /// <param name="userMessageText">User's active turn message text.</param>
    /// <param name="fallbackLocale">Optional fallback locale override when the message contains only digits/symbols.</param>
    /// <returns>The resolved two-letter locale (<c>ru</c>, <c>cs</c>, or <c>en</c>).</returns>
    public string DetectUserTurnLocale(string? userMessageText, string? fallbackLocale = null)
    {
        string normalizedFallback = string.IsNullOrWhiteSpace(fallbackLocale)
            ? _defaultFallbackLocale
            : NormalizeLocale(fallbackLocale);
        if (string.IsNullOrWhiteSpace(userMessageText))
        {
            return normalizedFallback;
        }

        string masked = MaskQuotedAndCodeTokens(userMessageText);
        CountScriptsAndDiacritics(masked, out int cyrillicLetters, out int czechDiacriticCount, out int latinLetters);

        if (cyrillicLetters > 0 && cyrillicLetters * 2 >= latinLetters)
        {
            return RussianLocale;
        }

        if (cyrillicLetters >= 3)
        {
            return RussianLocale;
        }

        int czechWordHits = CountLexiconHits(masked, _czechLexicon);
        if (czechDiacriticCount > 0 || czechWordHits >= 2 || (czechWordHits == 1 && latinLetters <= 24))
        {
            return CzechLocale;
        }

        return latinLetters > 0 ? EnglishLocale : normalizedFallback;
    }

    /// <summary>
    /// Verifies that a single user-facing prose field matches <paramref name="expectedLocale"/> without unrequested language drift.
    /// </summary>
    /// <param name="prose">Generated user-facing statement, question, title, or disclaimer.</param>
    /// <param name="expectedLocale">Expected locale (<c>ru</c>, <c>cs</c>, or <c>en</c>).</param>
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
            _ => VerifyEnglishProse(sanitized),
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

    private static string MaskQuotedAndCodeTokens(string rawText)
    {
        string step1 = QuotedSpanRegex().Replace(rawText, " ");
        string step2 = LabPrefixTokenRegex().Replace(step1, " ");
        return FilenameSpanRegex().Replace(step2, " ");
    }

    private static string StripNeutralTokens(string text)
    {
        string step1 = NeutralTokenRegex().Replace(text, " ");
        return LabPrefixTokenRegex().Replace(step1, " ");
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

    private static int CountLexiconHits(string text, FrozenSet<string> lexicon) =>
        WordTokenRegex().Matches(text).Count(match => lexicon.Contains(match.Value));

    private static int CountUnapprovedLatinWords(string text) =>
        LatinWordTokenRegex().Matches(text)
            .Select(static match => match.Value.Replace("-", string.Empty, StringComparison.Ordinal))
            .Count(static normalized => normalized.Length > 2 && !_scientificLatinAllowlist.Contains(normalized));

    private static int CountCyrillicWords(string text) => CyrillicWordTokenRegex().Count(text);

    private static int CountAllWords(string text) => WordTokenRegex().Count(text);

    [GeneratedRegex(@"(?:""[^""]{1,80}""|«[^»]{1,80}»|„[^“”]{1,80}[“”]|`[^`]{1,80}`)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex QuotedSpanRegex();

    [GeneratedRegex(@"\b(?:S|P|B|U|KO|MO|F)_[A-Za-z\u00C0-\u017F0-9_-]+(?:\s+[A-Za-z\u00C0-\u017F0-9_-]+)?", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LabPrefixTokenRegex();

    [GeneratedRegex(@"\b[\p{L}\p{N}_.-]+\.(?:pdf|png|jpg|jpeg)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex FilenameSpanRegex();

    [GeneratedRegex(@"(?:\[(?:PATIENT|REDACTED_ID|REDACTED_CONTACT)\]|\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b|\b\d{1,7}-\d\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex NeutralTokenRegex();

    [GeneratedRegex(@"[\p{L}]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex WordTokenRegex();

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9-]*", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LatinWordTokenRegex();

    [GeneratedRegex(@"[\p{IsCyrillic}]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex CyrillicWordTokenRegex();
}
