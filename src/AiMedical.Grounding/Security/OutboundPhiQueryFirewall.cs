using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AiMedical.Domain.Ports;

namespace AiMedical.Grounding.Security;

/// <summary>
/// Deterministic pre-egress firewall that blocks email addresses, phone numbers, Czech rodne cislo identifiers,
/// SSN/national IDs, birth/calendar dates, clinical report demographic headers, blocklisted patient display names,
/// and un-pivoted Cyrillic/Czech conversational prose before any outbound biomedical HTTP request is transmitted.
/// </summary>
public sealed partial class OutboundPhiQueryFirewall : IOutboundPhiQueryFirewall
{
    private const int MaxAllowedQueryCharacters = 420;

    private static readonly HashSet<string> _medicalEponymQualifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "DISEASE",
        "SYNDROME",
        "PHENOMENON",
        "SIGN",
        "TEST",
        "SCORE",
        "EQUATION",
        "FORMULA",
        "CRITERIA",
        "PALSY",
        "THYROIDITIS",
        "CHOREA",
        "LYMPHOMA",
    };

    private static readonly Dictionary<string, string> _singleConceptLocalizedPivots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["S_ALKALICKA FOSFATAZA"] = "alkaline phosphatase serum",
        ["ALKALICKA FOSFATAZA"] = "alkaline phosphatase",
        ["S_ALT"] = "alanine aminotransferase serum",
        ["S_AST"] = "aspartate aminotransferase serum",
        ["S_GGT"] = "gamma glutamyltransferase serum",
        ["S_GLUKOZA"] = "fasting plasma glucose",
        ["GLUKOZA"] = "glucose",
        ["S_KREATININ"] = "serum creatinine",
        ["KREATININ"] = "creatinine",
        ["S_TSH"] = "thyrotropin TSH",
        ["S_FT4"] = "free thyroxine fT4",
        ["S_BILIRUBIN"] = "bilirubin serum",
        ["KO_LEU"] = "leukocytes white blood cell count",
        ["KO_HB"] = "hemoglobin",
        ["KO_PLT"] = "platelet count",
        ["КРЕАТИНИН"] = "creatinine",
        ["ЩЕЛОЧНАЯ ФОСФАТАЗА"] = "alkaline phosphatase",
        ["ЩФ"] = "alkaline phosphatase",
        ["ГЛЮКОЗА"] = "glucose",
        ["ГЛЮКОЗА ВЕНОЗНОЙ ПЛАЗМЫ"] = "venous plasma glucose",
        ["ТТГ"] = "thyrotropin TSH",
        ["БИОТИН"] = "biotin",
        ["КРЕАТИН"] = "creatine",
        ["ХОЛЕКАЛЬЦИФЕРОЛ"] = "cholecalciferol vitamin D3",
        ["МЕТФОРМИН"] = "metformin",
        ["ЛЕВОТИРОКСИН"] = "levothyroxine",
    };

    private readonly HashSet<string> _defaultPatientNameBlocklist;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboundPhiQueryFirewall"/> class.
    /// </summary>
    /// <param name="defaultPatientNameBlocklist">Optional baseline set of known patient display names to block on all inspections.</param>
    public OutboundPhiQueryFirewall(IEnumerable<string>? defaultPatientNameBlocklist = null)
    {
        _defaultPatientNameBlocklist = defaultPatientNameBlocklist is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(
                defaultPatientNameBlocklist.Where(static name => !string.IsNullOrWhiteSpace(name)).Select(static name => name.Trim()),
                StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public PhiFirewallValidationResult ValidateQuery(
        BiomedicalEvidenceQuery query,
        IReadOnlySet<string>? patientNameBlocklist = null)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.MaxChunks <= 0)
        {
            return Rejected(
                PhiViolationKind.EmptyOrInvalidQuery,
                "BiomedicalEvidenceQuery.MaxChunks must be greater than zero.");
        }

        bool hasCodes = query.LoincCodes.Count > 0 || query.RxCuis.Count > 0;
        if (string.IsNullOrWhiteSpace(query.CanonicalEnglishQuery))
        {
            if (!hasCodes)
            {
                return Rejected(
                    PhiViolationKind.EmptyOrInvalidQuery,
                    "BiomedicalEvidenceQuery requires a non-empty CanonicalEnglishQuery or at least one LOINC/RxCUI code.");
            }

            string synthesized = SynthesizeCodeOnlyQuery(query);
            return new PhiFirewallValidationResult(
                IsAllowed: true,
                NormalizedCanonicalQuery: synthesized,
                Violations: [],
                RedactedDiagnostics: []);
        }

        return ValidateRawSearchString(query.CanonicalEnglishQuery, patientNameBlocklist);
    }

    /// <inheritdoc />
    public PhiFirewallValidationResult ValidateRawSearchString(
        string? rawSearchText,
        IReadOnlySet<string>? patientNameBlocklist = null)
    {
        if (string.IsNullOrWhiteSpace(rawSearchText))
        {
            return Rejected(
                PhiViolationKind.EmptyOrInvalidQuery,
                "Outbound biomedical search string must not be null or whitespace.");
        }

        string normalizedTypography = NormalizeScientificTypography(rawSearchText);
        if (normalizedTypography.Length > MaxAllowedQueryCharacters)
        {
            return Rejected(
                PhiViolationKind.ExcessiveQueryLengthOrProseDetected,
                $"Outbound query length exceeds maximum canonical limit ({MaxAllowedQueryCharacters} characters).");
        }

        var violations = new List<PhiViolationKind>();
        var diagnostics = new List<string>();
        string foldedAscii = FoldDiacriticsToUpperAscii(normalizedTypography);

        InspectIdentifiersAndContacts(normalizedTypography, foldedAscii, violations, diagnostics);
        InspectDatesAndHeaders(normalizedTypography, foldedAscii, violations, diagnostics);
        InspectBlocklistedNames(normalizedTypography, foldedAscii, patientNameBlocklist, violations, diagnostics);

        string candidateQuery = TryPivotExactSingleConcept(normalizedTypography, foldedAscii);
        InspectCanonicalEnglishCompliance(candidateQuery, violations, diagnostics);

        if (violations.Count > 0)
        {
            return new PhiFirewallValidationResult(
                IsAllowed: false,
                NormalizedCanonicalQuery: null,
                Violations: violations,
                RedactedDiagnostics: diagnostics);
        }

        return new PhiFirewallValidationResult(
            IsAllowed: true,
            NormalizedCanonicalQuery: candidateQuery,
            Violations: [],
            RedactedDiagnostics: []);
    }

    /// <inheritdoc />
    public BiomedicalEvidenceQuery EnforceAndNormalize(
        BiomedicalEvidenceQuery query,
        IReadOnlySet<string>? patientNameBlocklist = null)
    {
        ArgumentNullException.ThrowIfNull(query);

        PhiFirewallValidationResult validation = ValidateQuery(query, patientNameBlocklist);
        if (!validation.IsAllowed || validation.NormalizedCanonicalQuery is null)
        {
            throw new PhiEgressBlockedException(validation.Violations, validation.RedactedDiagnostics);
        }

        return query with
        {
            CanonicalEnglishQuery = validation.NormalizedCanonicalQuery,
        };
    }

    /// <inheritdoc />
    public string EnforceAndNormalizeString(
        string rawSearchText,
        IReadOnlySet<string>? patientNameBlocklist = null)
    {
        PhiFirewallValidationResult validation = ValidateRawSearchString(rawSearchText, patientNameBlocklist);
        if (!validation.IsAllowed || validation.NormalizedCanonicalQuery is null)
        {
            throw new PhiEgressBlockedException(validation.Violations, validation.RedactedDiagnostics);
        }

        return validation.NormalizedCanonicalQuery;
    }

    private static PhiFirewallValidationResult Rejected(PhiViolationKind kind, string redactedMessage) =>
        new(
            IsAllowed: false,
            NormalizedCanonicalQuery: null,
            Violations: [kind],
            RedactedDiagnostics: [redactedMessage]);

    private static string SynthesizeCodeOnlyQuery(BiomedicalEvidenceQuery query)
    {
        var tokens = new List<string>(query.LoincCodes.Count + query.RxCuis.Count);
        foreach (var loinc in query.LoincCodes)
        {
            tokens.Add($"LOINC {loinc.Value}");
        }

        foreach (var rxCui in query.RxCuis)
        {
            tokens.Add($"RxCUI {rxCui.Value}");
        }

        return string.Join(' ', tokens);
    }

    private static void InspectIdentifiersAndContacts(
        string text,
        string foldedAscii,
        List<PhiViolationKind> violations,
        List<string> diagnostics)
    {
        if (EmailRegex().IsMatch(text))
        {
            AddViolation(violations, diagnostics, PhiViolationKind.EmailAddressDetected, "Blocked email address pattern in grounding query.");
        }

        if (CzechRodneCisloSlashRegex().IsMatch(text) || HasSlashlessCzechRodneCislo(text))
        {
            AddViolation(violations, diagnostics, PhiViolationKind.CzechRodneCisloDetected, "Blocked Czech rodne cislo national identifier pattern in grounding query.");
        }

        if (NationalIdRegex().IsMatch(text) || LabeledNationalIdRegex().IsMatch(foldedAscii))
        {
            AddViolation(violations, diagnostics, PhiViolationKind.NationalIdentifierDetected, "Blocked SSN or national civil/insurance identifier pattern in grounding query.");
        }

        if (PhoneNumberRegex().IsMatch(text))
        {
            AddViolation(violations, diagnostics, PhiViolationKind.PhoneNumberDetected, "Blocked telephone number pattern in grounding query.");
        }
    }

    private static void InspectDatesAndHeaders(
        string text,
        string foldedAscii,
        List<PhiViolationKind> violations,
        List<string> diagnostics)
    {
        if (IsoCalendarDateRegex().IsMatch(text)
            || EuropeanOrUsDateRegex().IsMatch(text)
            || WrittenFullDateRegex().IsMatch(foldedAscii))
        {
            AddViolation(
                violations,
                diagnostics,
                PhiViolationKind.CalendarDateOrBirthDateDetected,
                "Blocked full calendar or birth-date pattern outside bare publication-year filters.");
        }

        if (PatientHeaderMarkerRegex().IsMatch(foldedAscii) || CyrillicHeaderMarkerRegex().IsMatch(text))
        {
            AddViolation(
                violations,
                diagnostics,
                PhiViolationKind.PatientHeaderMarkerDetected,
                "Blocked clinical report patient/demographic header marker in grounding query.");
        }
    }

    private void InspectBlocklistedNames(
        string text,
        string foldedAscii,
        IReadOnlySet<string>? callBlocklist,
        List<PhiViolationKind> violations,
        List<string> diagnostics)
    {
        if (_defaultPatientNameBlocklist.Count == 0 && (callBlocklist is null || callBlocklist.Count == 0))
        {
            return;
        }

        var combinedNames = new HashSet<string>(_defaultPatientNameBlocklist, StringComparer.OrdinalIgnoreCase);
        if (callBlocklist is not null)
        {
            foreach (string entry in callBlocklist.Where(static candidate => !string.IsNullOrWhiteSpace(candidate)))
            {
                combinedNames.Add(entry.Trim());
            }
        }

        string[] queryTokens = TokenizeAlphaWords(foldedAscii);
        string[] rawTokens = TokenizeUnicodeWords(text);

        if (combinedNames.Any(rawBlockedName => MatchesBlockedName(text, foldedAscii, queryTokens, rawTokens, rawBlockedName)))
        {
            AddViolation(
                violations,
                diagnostics,
                PhiViolationKind.BlocklistedPatientNameDetected,
                "Blocked known patient display name token in grounding query.");
        }
    }

    private static bool MatchesBlockedName(
        string originalQuery,
        string foldedQuery,
        string[] queryAsciiTokens,
        string[] queryUnicodeTokens,
        string blockedDisplayName)
    {
        if (originalQuery.Contains(blockedDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string foldedBlocked = FoldDiacriticsToUpperAscii(blockedDisplayName).Trim();
        if (foldedBlocked.Length >= 3 && ContainsWholePhrase(foldedQuery, foldedBlocked))
        {
            return true;
        }

        string[] blockedUnicodeParts = TokenizeUnicodeWords(blockedDisplayName);
        if (blockedUnicodeParts.Any(unicodePart =>
                unicodePart.Length >= 3
                && queryUnicodeTokens.Contains(unicodePart, StringComparer.OrdinalIgnoreCase)
                && !IsEponymContext(queryAsciiTokens, FoldDiacriticsToUpperAscii(unicodePart))))
        {
            return true;
        }

        string[] blockedAsciiParts = TokenizeAlphaWords(foldedBlocked);
        return blockedAsciiParts.Any(part =>
            part.Length >= 3
            && !IsEponymContext(queryAsciiTokens, part)
            && queryAsciiTokens.Contains(part, StringComparer.Ordinal));
    }

    private static bool IsEponymContext(string[] queryAsciiTokens, string candidateToken)
    {
        bool matchedAny = false;
        for (int index = 0; index < queryAsciiTokens.Length; index++)
        {
            if (!string.Equals(queryAsciiTokens[index], candidateToken, StringComparison.Ordinal))
            {
                continue;
            }

            matchedAny = true;
            bool followedByQualifier = index + 1 < queryAsciiTokens.Length
                && _medicalEponymQualifiers.Contains(queryAsciiTokens[index + 1]);
            if (!followedByQualifier)
            {
                return false;
            }
        }

        return matchedAny;
    }

    private static bool ContainsWholePhrase(string haystack, string phrase)
    {
        int index = haystack.IndexOf(phrase, StringComparison.Ordinal);
        while (index >= 0)
        {
            bool startBoundary = index == 0 || !char.IsAsciiLetterOrDigit(haystack[index - 1]);
            int end = index + phrase.Length;
            bool endBoundary = end >= haystack.Length || !char.IsAsciiLetterOrDigit(haystack[end]);
            if (startBoundary && endBoundary)
            {
                return true;
            }

            index = haystack.IndexOf(phrase, index + 1, StringComparison.Ordinal);
        }

        return false;
    }

    private static string TryPivotExactSingleConcept(string normalizedTypography, string foldedAscii)
    {
        if (_singleConceptLocalizedPivots.TryGetValue(normalizedTypography, out string? directPivot))
        {
            return directPivot;
        }

        if (_singleConceptLocalizedPivots.TryGetValue(foldedAscii, out string? asciiPivot))
        {
            return asciiPivot;
        }

        return normalizedTypography;
    }

    private static void InspectCanonicalEnglishCompliance(
        string candidateQuery,
        List<PhiViolationKind> violations,
        List<string> diagnostics)
    {
        if (CyrillicScriptRegex().IsMatch(candidateQuery) || NonAsciiCharacterRegex().IsMatch(candidateQuery))
        {
            AddViolation(
                violations,
                diagnostics,
                PhiViolationKind.NonCanonicalLanguageOrScriptDetected,
                "Blocked non-ASCII / non-canonical Cyrillic or Czech diacritic text; queries must be pivoted to canonical English/LOINC/RxNorm.");
            return;
        }

        string upper = candidateQuery.ToUpperInvariant();
        if (ConversationalCzechOrRussianAsciiRegex().IsMatch(upper))
        {
            AddViolation(
                violations,
                diagnostics,
                PhiViolationKind.NonCanonicalLanguageOrScriptDetected,
                "Blocked un-pivoted conversational Czech or Russian phrasing in grounding query.");
        }

        if (FirstPersonPatientProseRegex().IsMatch(upper))
        {
            AddViolation(
                violations,
                diagnostics,
                PhiViolationKind.ExcessiveQueryLengthOrProseDetected,
                "Blocked raw first-person conversational prose; grounding queries must contain only canonical clinical/exercise concepts.");
        }
    }

    private static bool HasSlashlessCzechRodneCislo(string text) =>
        TenDigitTokenRegex()
            .Matches(text)
            .Select(static match => match.Value)
            .Any(IsValidSlashlessRodneCisloToken);

    private static bool IsValidSlashlessRodneCisloToken(string digits)
    {
        int month = ((digits[2] - '0') * 10) + (digits[3] - '0');
        int day = ((digits[4] - '0') * 10) + (digits[5] - '0');
        bool validRcMonth = month is (>= 1 and <= 12) or (>= 21 and <= 32) or (>= 51 and <= 62) or (>= 71 and <= 82);
        if (!validRcMonth || day is < 1 or > 31)
        {
            return false;
        }

        return digits.EndsWith("0000", StringComparison.Ordinal)
            || (long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long numericValue) && numericValue % 11 == 0);
    }

    private static string NormalizeScientificTypography(string rawText)
    {
        var builder = new StringBuilder(rawText.Length);
        bool previousSpace = false;

        foreach (char character in rawText.Trim())
        {
            string? mapped = character switch
            {
                '\u00B5' or '\u03BC' => "u",
                '\u2013' or '\u2014' or '\u2212' => "-",
                '\u2018' or '\u2019' => "'",
                '\u201C' or '\u201D' => "\"",
                '\u2265' => ">=",
                '\u2264' => "<=",
                _ => null,
            };

            if (mapped is not null)
            {
                builder.Append(mapped);
                previousSpace = false;
            }
            else if (char.IsWhiteSpace(character))
            {
                if (builder.Length > 0 && !previousSpace)
                {
                    builder.Append(' ');
                    previousSpace = true;
                }
            }
            else if (!char.IsControl(character))
            {
                builder.Append(character);
                previousSpace = false;
            }
        }

        if (builder.Length > 0 && builder[^1] == ' ')
        {
            builder.Length--;
        }

        return builder.ToString();
    }

    private static string FoldDiacriticsToUpperAscii(string input)
    {
        string decomposed = input.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);

        foreach (char character in decomposed)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToUpperInvariant(character));
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static string[] TokenizeAlphaWords(string asciiUpperText) =>
        AsciiWordTokenRegex()
            .Matches(asciiUpperText)
            .Select(static match => match.Value)
            .ToArray();

    private static string[] TokenizeUnicodeWords(string text) =>
        UnicodeWordTokenRegex()
            .Matches(text)
            .Select(static match => match.Value)
            .ToArray();

    private static void AddViolation(
        List<PhiViolationKind> violations,
        List<string> diagnostics,
        PhiViolationKind kind,
        string diagnostic)
    {
        if (!violations.Contains(kind))
        {
            violations.Add(kind);
            diagnostics.Add(diagnostic);
        }
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\b[0-9]{2}(?:0[1-9]|1[0-2]|2[1-9]|3[0-2]|5[1-9]|6[0-2]|7[1-9]|8[0-2])(?:0[1-9]|[12][0-9]|3[01])\s*/\s*[0-9]{3,4}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex CzechRodneCisloSlashRegex();

    [GeneratedRegex(@"\b[0-9]{10}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex TenDigitTokenRegex();

    [GeneratedRegex(@"\b(?:[0-9]{3}-[0-9]{2}-[0-9]{4}|[0-9]{3}-[0-9]{3}-[0-9]{3}[\s-][0-9]{2})\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex NationalIdRegex();

    [GeneratedRegex(@"\b(?:RODNE\s*CISLO|CISLO\s*POJISTENCE|RC\s*[:=]|SSN\s*[:=]|MRN\s*[:=])\s*[0-9A-Z/-]{5,14}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LabeledNationalIdRegex();

    [GeneratedRegex(@"(?:(?:^|[^\w])\+[0-9]{9,15}\b|(?:^|[^\w])\+?[0-9]{1,3}[\s.-](?:\([0-9]{2,4}\)|[0-9]{2,4})[\s.-][0-9]{3}[\s.-][0-9]{3,4}\b|\([0-9]{3}\)[\s.-]?[0-9]{3}[\s.-][0-9]{4}\b|\b[0-9]{3}[-.][0-9]{3}[-.][0-9]{4}\b|\b[0-9]{3}\s+[0-9]{3}\s+[0-9]{3,4}\b)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex PhoneNumberRegex();

    [GeneratedRegex(@"\b(?:19|20)[0-9]{2}[-/.](?:0?[1-9]|1[0-2])[-/.](?:0?[1-9]|[12][0-9]|3[01])\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex IsoCalendarDateRegex();

    [GeneratedRegex(@"\b(?:(?:0?[1-9]|[12][0-9]|3[01])\.\s*(?:0?[1-9]|1[0-2])\.\s*(?:19|20)?[0-9]{2}|(?:0?[1-9]|[12][0-9]|3[01])[-/](?:0?[1-9]|1[0-2])[-/](?:19|20)[0-9]{2}|(?:0?[1-9]|1[0-2])/(?:0?[1-9]|[12][0-9]|3[01])/(?:19|20)[0-9]{2})\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex EuropeanOrUsDateRegex();

    [GeneratedRegex(@"\b(?:(?:JAN(?:UARY)?|FEB(?:RUARY)?|MAR(?:CH)?|APR(?:IL)?|MAY|JUN(?:E)?|JUL(?:Y)?|AUG(?:UST)?|SEP(?:TEMBER)?|OCT(?:OBER)?|NOV(?:EMBER)?|DEC(?:EMBER)?)\s+(?:0?[1-9]|[12][0-9]|3[01])(?:ST|ND|RD|TH)?,?\s+(?:19|20)[0-9]{2}|(?:0?[1-9]|[12][0-9]|3[01])\s+(?:JAN(?:UARY)?|FEB(?:RUARY)?|MAR(?:CH)?|APR(?:IL)?|MAY|JUN(?:E)?|JUL(?:Y)?|AUG(?:UST)?|SEP(?:TEMBER)?|OCT(?:OBER)?|NOV(?:EMBER)?|DEC(?:EMBER)?)\s+(?:19|20)[0-9]{2})\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex WrittenFullDateRegex();

    [GeneratedRegex(@"(?:\bPACIENT(?:KA)?\s*:|\bRODNE\s+CISLO\s*:?|\bCISLO\s+POJISTENCE\s*:?|\bJMENO\s*:|\bPRIJMENI\s*:|\bDATUM\s+NAROZENI\s*:?|\bBYDLISTE\s*:|\bPATIENT(?:\s+NAME)?\s*:|\bFULL\s+NAME\s*:|\bDATE\s+OF\s+BIRTH\s*:?|\bBIRTH\s+DATE\s*:?|\bDOB\s*:|\bMRN\s*:|\bMEDICAL\s+RECORD\s+NUMBER\s*:?|\bSOCIAL\s+SECURITY\s*:?)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex PatientHeaderMarkerRegex();

    [GeneratedRegex(@"(?:(?i:пациент(?:ка)?)\s*:|(?i:ф\.?\s*и\.?\s*о\.?)\s*:|(?i:дата\s+рождения)|(?i:снилс)|(?i:полис\s+омс))", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex CyrillicHeaderMarkerRegex();

    [GeneratedRegex(@"\p{IsCyrillic}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex CyrillicScriptRegex();

    [GeneratedRegex(@"[^\u0020-\u007E]", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex NonAsciiCharacterRegex();

    [GeneratedRegex(@"\b(?:PROC|PROSIM|JSEM|KTERE|ZVYSENA|SNIZENA|HLADINA|VYSLEDKY|ODBER|POCHEMU|ANALIZ|KROVI|POVYSHEN|REBENKA|MOEGO)\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ConversationalCzechOrRussianAsciiRegex();

    [GeneratedRegex(@"\b(?:WHY\s+IS\s+MY|MY\s+(?:SON|DAUGHTER|CHILD|HUSBAND|WIFE|DOCTOR|LAB\s+REPORT)|I\s+(?:HAVE\s+BEEN\s+TAKING|TOOK|FEEL|UPLOADED))\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex FirstPersonPatientProseRegex();

    [GeneratedRegex(@"[A-Z]{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex AsciiWordTokenRegex();

    [GeneratedRegex(@"\p{L}{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex UnicodeWordTokenRegex();
}
