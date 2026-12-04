using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AiMedical.ClinicalEngine.Standardization;

/// <summary>
/// Deterministic lexical normalization, report-mark stripping, timing/specimen prefix splitting,
/// and <c>Name (ABBR)</c> seam decomposition ported from <c>mirobody/standardize/fold.py</c> and <c>lexical.py</c> (<c>SPEC-09</c>).
/// </summary>
public static partial class NameKeyFolder
{
    private static readonly string[] _trailingAssayWords =
    [
        "определение", "анализ", "исследование", "тест",
        "stanovení", "stanoveni", "vyšetření", "vysetreni",
        "determination", "measurement", "assay",
    ];

    /// <summary>
    /// Converts a string to lowercase invariant characters without triggering <c>CA1308</c> round-trip warnings.
    /// </summary>
    /// <param name="value">Input string.</param>
    /// <returns>Lowercase invariant string.</returns>
    public static string ToLowerInvariantFast(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return string.Create(value.Length, value, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                span[i] = char.ToLowerInvariant(src[i]);
            }
        });
    }

    /// <summary>
    /// Folds a printed indicator or symptom name into a canonical lookup key without translating or guessing.
    /// </summary>
    /// <param name="raw">Raw printed string.</param>
    /// <returns>Normalized lowercase NFKC key with collapsed whitespace and stripped outer punctuation.</returns>
    public static string FoldKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string nfkc = ToLowerInvariantFast(raw.Normalize(NormalizationForm.FormKC));
        StringBuilder sb = new(nfkc.Length);
        bool prevSpace = true;

        foreach (char ch in nfkc)
        {
            char mapped = ch switch
            {
                '–' or '—' or '−' => '-',
                _ => ch,
            };

            if (char.IsWhiteSpace(mapped))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(mapped);
                prevSpace = false;
            }
        }

        return sb.ToString().Trim(' ', ':', ';', '.', ',', '*', '★', '☆', '↑', '↓');
    }

    /// <summary>
    /// Strips leading row numbers, flag stars, and trailing non-semantic assay words (<c>SPEC-09</c> Step 2).
    /// </summary>
    /// <param name="rawName">Raw printed indicator name.</param>
    /// <returns>Cleaned indicator key.</returns>
    public static string StripReportMarks(string? rawName)
    {
        string folded = FoldKey(rawName);
        if (folded.Length == 0)
        {
            return string.Empty;
        }

        folded = LeadingRowNumberRegex().Replace(folded, string.Empty).Trim();
        foreach (string suffix in _trailingAssayWords)
        {
            if (folded.Length > suffix.Length + 2 && folded.EndsWith(" " + suffix, StringComparison.Ordinal))
            {
                folded = folded[..^(suffix.Length + 1)].Trim();
                break;
            }
        }

        return folded;
    }

    /// <summary>
    /// Splits <c>"Stem (Inner)"</c> into <c>(Stem, Inner)</c> when the label ends with a balanced parenthetical.
    /// </summary>
    /// <param name="foldedName">Cleaned folded name.</param>
    /// <param name="stem">Outer stem before parentheses.</param>
    /// <param name="inner">Parenthetical abbreviation or qualifier.</param>
    /// <returns><see langword="true"/> if a trailing parenthetical seam was present.</returns>
    public static bool TrySplitParentheticalSeam(string foldedName, out string stem, out string inner)
    {
        stem = string.Empty;
        inner = string.Empty;
        if (string.IsNullOrWhiteSpace(foldedName) || !foldedName.EndsWith(')'))
        {
            return false;
        }

        int openIdx = foldedName.LastIndexOf('(');
        if (openIdx <= 0)
        {
            return false;
        }

        stem = foldedName[..openIdx].Trim();
        inner = foldedName[(openIdx + 1)..^1].Trim();
        return stem.Length > 0 && inner.Length > 0;
    }

    /// <summary>
    /// Extracts draw-timing qualifiers (<c>fasting</c>, <c>2h_post</c>, <c>trough</c>) so timed draws never collapse onto random codes.
    /// </summary>
    /// <param name="foldedName">Cleaned folded name.</param>
    /// <param name="analyteStem">Remaining analyte stem.</param>
    /// <param name="timingQualifier">Canonical timing token, or <c>""</c> when none.</param>
    /// <returns><see langword="true"/> when a timing qualifier was extracted.</returns>
    public static bool TrySplitDrawTiming(string foldedName, out string analyteStem, out string timingQualifier)
    {
        analyteStem = foldedName;
        timingQualifier = string.Empty;
        if (string.IsNullOrWhiteSpace(foldedName))
        {
            return false;
        }

        if (FastingTokenRegex().IsMatch(foldedName))
        {
            string stripped = FastingTokenRegex().Replace(foldedName, " ").Trim();
            stripped = MultiSpaceRegex().Replace(stripped, " ");
            if (stripped.Length > 0)
            {
                analyteStem = stripped;
                timingQualifier = "fasting";
                return true;
            }
        }

        if (TwoHourPostRegex().IsMatch(foldedName))
        {
            string stripped = TwoHourPostRegex().Replace(foldedName, " ").Trim();
            stripped = MultiSpaceRegex().Replace(stripped, " ");
            if (stripped.Length > 0)
            {
                analyteStem = stripped;
                timingQualifier = "2h_post";
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Extracts explicit specimen words (<c>Ser/Plas</c>, <c>Urine</c>, <c>Bld</c>, <c>CSF</c>) from a label or specimen column.
    /// </summary>
    /// <param name="foldedName">Cleaned folded name.</param>
    /// <param name="explicitSpecimenText">Optional specimen column text.</param>
    /// <param name="strippedStem">Stem with specimen prefix/suffix removed.</param>
    /// <returns>Canonical LOINC specimen family (<c>"Ser/Plas"</c>, <c>"Urine"</c>, <c>"Bld"</c>, <c>"CSF"</c>), or <c>null</c>.</returns>
    public static string? ExtractSpecimenHint(string foldedName, string? explicitSpecimenText, out string strippedStem)
    {
        strippedStem = foldedName;
        string specFold = FoldKey(explicitSpecimenText);
        if (specFold.Length > 0)
        {
            string? explicitMatch = MatchSpecimenWord(specFold);
            if (explicitMatch is not null)
            {
                return explicitMatch;
            }
        }

        if (UrinePrefixRegex().IsMatch(foldedName))
        {
            strippedStem = MultiSpaceRegex().Replace(UrinePrefixRegex().Replace(foldedName, " "), " ").Trim();
            return "Urine";
        }

        if (SerumPrefixRegex().IsMatch(foldedName))
        {
            strippedStem = MultiSpaceRegex().Replace(SerumPrefixRegex().Replace(foldedName, " "), " ").Trim();
            return "Ser/Plas";
        }

        return null;
    }

    /// <summary>
    /// Strips diacritics (Czech háčky/čárky) and normalizes Russian <c>ё</c> to <c>е</c> as a secondary lexical key.
    /// </summary>
    /// <param name="folded">Primary folded key.</param>
    /// <returns>Diacritic-stripped fallback key.</returns>
    public static string FoldSecondaryAsciiCyrillic(string folded)
    {
        if (string.IsNullOrEmpty(folded))
        {
            return string.Empty;
        }

        string formD = folded.Replace('ё', 'е').Normalize(NormalizationForm.FormD);
        StringBuilder sb = new(formD.Length);
        foreach (char c in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static string? MatchSpecimenWord(string spec)
    {
        if (spec.Contains("urin", StringComparison.Ordinal) || spec.Contains("моч", StringComparison.Ordinal) || spec.Contains("moč", StringComparison.Ordinal) || spec.Contains("moc", StringComparison.Ordinal))
        {
            return "Urine";
        }

        if (spec.Contains("ser", StringComparison.Ordinal) || spec.Contains("plas", StringComparison.Ordinal) || spec.Contains("сыворот", StringComparison.Ordinal) || spec.Contains("плазм", StringComparison.Ordinal) || spec.Contains("sér", StringComparison.Ordinal))
        {
            return "Ser/Plas";
        }

        if (spec.Contains("csf", StringComparison.Ordinal) || spec.Contains("ликвор", StringComparison.Ordinal) || spec.Contains("mozkomíš", StringComparison.Ordinal))
        {
            return "CSF";
        }

        if (spec.Contains("blood", StringComparison.Ordinal) || spec.Contains("кров", StringComparison.Ordinal) || spec.Contains("krev", StringComparison.Ordinal))
        {
            return "Bld";
        }

        return null;
    }

    [GeneratedRegex(@"^\d{1,3}[\.\)]\s*", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LeadingRowNumberRegex();

    [GeneratedRegex(@"\b(?:fasting|натощак|nalačno|nalacno)\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FastingTokenRegex();

    [GeneratedRegex(@"(?:\b2\s*h(?:our)?s?\b|\b120\s*min\b|через\s*2\s*ч(?:аса)?)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TwoHourPostRegex();

    [GeneratedRegex(@"\b(?:urine|urinary|в моче|мочи|моча|v moči|močový)\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UrinePrefixRegex();

    [GeneratedRegex(@"\b(?:serum|plasma|сывороточный|сыворотки|в сыворотке|sérum|v séru)\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SerumPrefixRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MultiSpaceRegex();
}
