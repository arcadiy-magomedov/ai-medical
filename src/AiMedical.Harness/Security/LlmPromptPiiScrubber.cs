using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;

namespace AiMedical.Harness.Security;

/// <summary>
/// Deterministic pre-inference civil and contact PII scrubber that replaces patient names, header names,
/// Czech rodne cislo and national IDs, SSNs, email addresses, telephone numbers, street addresses, and
/// local/upload file paths with stable pseudonymous tokens (<c>[PATIENT]</c>, <c>[REDACTED_ID]</c>, <c>[REDACTED_CONTACT]</c>)
/// before any text reaches a <c>CopilotSession</c> across <c>copilot</c>, <c>openai_compatible</c>, or <c>azure_foundry</c>.
/// </summary>
public sealed partial class LlmPromptPiiScrubber
{
    /// <summary>
    /// Pseudonymous replacement token for patient names and demographic name headers.
    /// </summary>
    public const string PatientToken = "[PATIENT]";

    /// <summary>
    /// Pseudonymous replacement token for Czech rodne cislo, SSNs, MRNs, and national/insurance identifiers.
    /// </summary>
    public const string RedactedIdToken = "[REDACTED_ID]";

    /// <summary>
    /// Pseudonymous replacement token for email addresses, phone numbers, street addresses, and file paths.
    /// </summary>
    public const string RedactedContactToken = "[REDACTED_CONTACT]";

    /// <summary>
    /// Pseudonymous replacement token for labeled calendar dates of birth.
    /// </summary>
    public const string RedactedDobToken = "[REDACTED_DOB]";

    private static readonly FrozenSet<string> _honorificTokens = new[]
    {
        "mudr",
        "mvdr",
        "mddr",
        "mdr",
        "pharmdr",
        "paeddr",
        "rndr",
        "phdr",
        "judr",
        "thdr",
        "ing",
        "mgr",
        "bc",
        "prof",
        "doc",
        "csc",
        "drsc",
        "phd",
        "dis",
        "mba",
        "mph",
        "msc",
        "md",
        "mr",
        "mrs",
        "ms",
        "miss",
        "dr",
        "pan",
        "pani",
        "paní",
        "slecna",
        "slečna",
        "г-н",
        "г-жа",
        "гр",
        "д-р",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions _relaxedJsonSerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions _permissiveJsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly FrozenSet<string> _medicalEponymQualifiers = new[]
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
        "SARCOMA",
        "INDEX",
        "METHOD",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly FrozenSet<string> _baselineKnownNames;

    /// <summary>
    /// Initializes a new instance of the <see cref="LlmPromptPiiScrubber"/> class.
    /// </summary>
    /// <param name="baselineKnownNames">Optional baseline patient names/aliases always scrubbed on every invocation.</param>
    public LlmPromptPiiScrubber(IEnumerable<string>? baselineKnownNames = null)
    {
        _baselineKnownNames = baselineKnownNames is null
            ? FrozenSet<string>.Empty
            : baselineKnownNames
                .Where(static n => !string.IsNullOrWhiteSpace(n))
                .Select(static n => n.Trim())
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gets the immutable baseline set of patient names and aliases configured on this scrubber instance.
    /// </summary>
    public IReadOnlySet<string> BaselineKnownNames => _baselineKnownNames;

    /// <summary>
    /// Extracts the complete set of patient display, legal, and alias names from a <see cref="PatientProfile"/> for scrubbing.
    /// </summary>
    /// <param name="profile">The patient profile whose civil name tokens must never reach an LLM.</param>
    /// <returns>A case-insensitive read-only set of patient name strings and multi-character name parts.</returns>
    public static IReadOnlySet<string> ExtractKnownPatientNames(PatientProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddProfileNames(names, profile);
        return names;
    }

    /// <summary>
    /// Extracts the combined set of patient display, legal, and alias names across an active <see cref="PatientProfile"/>
    /// and optional household <see cref="PatientProfile"/> records.
    /// </summary>
    /// <param name="activePatient">The active turn's patient profile.</param>
    /// <param name="householdPatients">Optional household patient profiles from <c>medical.db</c>.</param>
    /// <returns>A case-insensitive read-only set of patient name strings and multi-character name parts.</returns>
    public static IReadOnlySet<string> ExtractKnownPatientNames(
        PatientProfile activePatient,
        IEnumerable<PatientProfile>? householdPatients)
    {
        ArgumentNullException.ThrowIfNull(activePatient);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddProfileNames(names, activePatient);
        if (householdPatients is not null)
        {
            foreach (PatientProfile member in householdPatients.OfType<PatientProfile>())
            {
                AddProfileNames(names, member);
            }
        }

        return names;
    }

    private static void AddProfileNames(HashSet<string> names, PatientProfile profile)
    {
        AddNameAndTokens(names, profile.DisplayName);
        AddNameAndTokens(names, profile.LegalFullName);
        foreach (string alias in profile.VerifiedNameAliases)
        {
            AddNameAndTokens(names, alias);
        }
    }

    /// <summary>
    /// Expands one or more collections of patient display/legal names into a case-insensitive blocklist set including individual name tokens.
    /// </summary>
    /// <param name="primaryNames">Optional primary patient names or baseline blocklist entries.</param>
    /// <param name="additionalNames">Optional per-turn or context-scoped patient names.</param>
    /// <returns>A case-insensitive read-only set of patient name phrases and tokens.</returns>
    public static IReadOnlySet<string> ExpandKnownPatientNames(
        IEnumerable<string>? primaryNames,
        IEnumerable<string>? additionalNames = null)
    {
        HashSet<string>? names = null;
        AppendNonBlankNames(ref names, primaryNames);
        AppendNonBlankNames(ref names, additionalNames);
        return names is null || names.Count == 0 ? FrozenSet<string>.Empty : names;
    }

    private static void AppendNonBlankNames(ref HashSet<string>? names, IEnumerable<string>? candidates)
    {
        if (candidates is null)
        {
            return;
        }

        foreach (string raw in candidates.Where(static item => !string.IsNullOrWhiteSpace(item)))
        {
            names ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddNameAndTokens(names, raw);
        }
    }

    /// <summary>
    /// Scrubs direct civil and contact identifiers from <paramref name="rawText"/> and returns the pseudonymized string.
    /// </summary>
    /// <param name="rawText">Raw input text prior to LLM prompt assembly.</param>
    /// <param name="knownPatientNames">Optional per-turn patient display/legal names and aliases.</param>
    /// <returns>The scrubbed text safe for inference.</returns>
    public string Scrub(string? rawText, IEnumerable<string>? knownPatientNames = null) =>
        ScrubDetailed(rawText, knownPatientNames).ScrubbedText;

    /// <summary>
    /// Scrubs all string property values and keys inside a JSON payload while preserving valid RFC 8259 JSON structure,
    /// falling back to <see cref="Scrub"/> when <paramref name="rawJson"/> is not valid JSON.
    /// </summary>
    /// <param name="rawJson">Raw JSON snapshot or free-text payload.</param>
    /// <param name="knownPatientNames">Optional per-turn patient display/legal names and aliases.</param>
    /// <returns>A PII-scrubbed JSON string (or scrubbed text if non-JSON).</returns>
    public string ScrubJsonPreservingStructure(string? rawJson, IEnumerable<string>? knownPatientNames = null)
    {
        if (string.IsNullOrEmpty(rawJson))
        {
            return string.Empty;
        }

        try
        {
            JsonNode? parsed = JsonNode.Parse(rawJson, nodeOptions: null, documentOptions: _permissiveJsonDocumentOptions);
            if (parsed is null)
            {
                return "null";
            }

            JsonNode? scrubbed = ScrubJsonNodeRecursive(parsed, knownPatientNames);
            return scrubbed?.ToJsonString(_relaxedJsonSerializerOptions) ?? "null";
        }
        catch (JsonException)
        {
            return Scrub(rawJson, knownPatientNames);
        }
        catch (ArgumentException)
        {
            return Scrub(rawJson, knownPatientNames);
        }
    }

    /// <summary>
    /// Scrubs direct civil and contact identifiers from <paramref name="rawText"/> and returns detailed redaction telemetry.
    /// </summary>
    /// <param name="rawText">Raw input text prior to LLM prompt assembly.</param>
    /// <param name="knownPatientNames">Optional per-turn patient display/legal names and aliases.</param>
    /// <returns>A <see cref="PiiScrubResult"/> containing the scrubbed text and redaction summary.</returns>
    public PiiScrubResult ScrubDetailed(string? rawText, IEnumerable<string>? knownPatientNames = null)
    {
        if (string.IsNullOrEmpty(rawText))
        {
            return new PiiScrubResult(string.Empty, 0, []);
        }

        var kinds = new List<PiiRedactionKind>(3);
        int redactionCount = 0;

        // Protect canonical 36-char UUIDs so identifier/phone patterns never corrupt provenance or observation IDs.
        var protectedUuids = new List<string>();
        string working = CanonicalUuidRegex().Replace(rawText, match =>
        {
            int idx = protectedUuids.Count;
            protectedUuids.Add(match.Value);
            return string.Create(CultureInfo.InvariantCulture, $"__UUID_GUARD_{idx}__");
        });

        working = ScrubFilePathsAndFilenames(working, ref redactionCount, kinds);
        working = ScrubEmails(working, ref redactionCount, kinds);
        working = ScrubIdentifiers(working, ref redactionCount, kinds);
        working = ScrubLabeledBirthDates(working, ref redactionCount, kinds);
        working = ScrubAddresses(working, ref redactionCount, kinds);
        working = ScrubPhoneNumbers(working, ref redactionCount, kinds);
        working = ScrubDemographicNameHeaders(working, ref redactionCount, kinds);
        working = ScrubKnownPatientNames(working, knownPatientNames, ref redactionCount, kinds);

        for (int idx = 0; idx < protectedUuids.Count; idx++)
        {
            string token = string.Create(CultureInfo.InvariantCulture, $"__UUID_GUARD_{idx}__");
            working = working.Replace(token, protectedUuids[idx], StringComparison.Ordinal);
        }

        return new PiiScrubResult(working, redactionCount, kinds);
    }

    private JsonNode? ScrubJsonNodeRecursive(JsonNode? node, IEnumerable<string>? knownPatientNames)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonValue value when value.TryGetValue<string>(out string? strValue):
                return JsonValue.Create(Scrub(strValue, knownPatientNames));
            case JsonValue scalar:
                return scalar.DeepClone();
            case JsonArray array:
                {
                    var scrubbedArray = new JsonArray();
                    foreach (JsonNode? element in array)
                    {
                        scrubbedArray.Add(ScrubJsonNodeRecursive(element, knownPatientNames));
                    }

                    return scrubbedArray;
                }

            case JsonObject obj:
                {
                    var scrubbedObj = new JsonObject();
                    foreach (KeyValuePair<string, JsonNode?> kv in obj)
                    {
                        string scrubbedKey = Scrub(kv.Key, knownPatientNames);
                        scrubbedObj[scrubbedKey] = ScrubJsonNodeRecursive(kv.Value, knownPatientNames);
                    }

                    return scrubbedObj;
                }

            default:
                return node.DeepClone();
        }
    }

    private static void AddNameAndTokens(HashSet<string> target, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return;
        }

        string trimmed = candidate.Trim();
        if (trimmed.Length >= 2)
        {
            target.Add(trimmed);
        }

        string stripped = StripHonorificsAndDegrees(trimmed);
        if (stripped.Length >= 2)
        {
            target.Add(stripped);
            AddCommaInvertedVariants(target, stripped);
        }

        foreach (string token in UnicodeWordRegex()
            .Matches(stripped.Length > 0 ? stripped : trimmed)
            .Select(static match => match.Value)
            .Where(static v => v.Length >= 3 && !_honorificTokens.Contains(v)))
        {
            target.Add(token);
        }
    }

    private static string StripHonorificsAndDegrees(string rawName)
    {
        string working = rawName.Trim(' ', ',', ';', '|');
        working = PostNominalDegreeRegex().Replace(working, string.Empty).Trim(' ', ',', ';');
        working = LeadingHonorificPrefixRegex().Replace(working, string.Empty).Trim(' ', ',', ';');
        return working;
    }

    private static void AddCommaInvertedVariants(HashSet<string> target, string strippedName)
    {
        if (strippedName.Contains(',', StringComparison.Ordinal))
        {
            string[] commaParts = strippedName.Split(',', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (commaParts.Length == 2)
            {
                string surname = StripHonorificsAndDegrees(commaParts[0]);
                string given = StripHonorificsAndDegrees(commaParts[1]);
                if (surname.Length >= 2 && given.Length >= 2)
                {
                    target.Add($"{surname}, {given}");
                    target.Add($"{given} {surname}");
                }
            }

            return;
        }

        string[] spaceParts = strippedName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (spaceParts.Length == 2
            && spaceParts[0].Length >= 2
            && spaceParts[1].Length >= 2
            && !_honorificTokens.Contains(spaceParts[0].TrimEnd('.'))
            && !_honorificTokens.Contains(spaceParts[1].TrimEnd('.')))
        {
            target.Add($"{spaceParts[1]}, {spaceParts[0]}");
        }
    }

    private static string ScrubFilePathsAndFilenames(string input, ref int count, List<PiiRedactionKind> kinds)
    {
        int localCount = 0;
        string step1 = WindowsOrUncPathRegex().Replace(input, _ =>
        {
            localCount++;
            return RedactedContactToken;
        });

        string step2 = UnixFileSystemPathRegex().Replace(step1, _ =>
        {
            localCount++;
            return RedactedContactToken;
        });

        string step3 = DocumentFilenameRegex().Replace(step2, _ =>
        {
            localCount++;
            return RedactedContactToken;
        });

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.ContactOrAddressOrPath);
        }

        return step3;
    }

    private static string ScrubEmails(string input, ref int count, List<PiiRedactionKind> kinds)
    {
        int localCount = 0;
        string result = EmailRegex().Replace(input, _ =>
        {
            localCount++;
            return RedactedContactToken;
        });

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.ContactOrAddressOrPath);
        }

        return result;
    }

    private static string ScrubIdentifiers(string input, ref int count, List<PiiRedactionKind> kinds)
    {
        int localCount = 0;

        string step1 = LabeledNationalIdRegex().Replace(input, match =>
        {
            localCount++;
            string label = match.Groups["label"].Value;
            return $"{label} {RedactedIdToken}";
        });

        string step2 = CzechRodneCisloSlashRegex().Replace(step1, _ =>
        {
            localCount++;
            return RedactedIdToken;
        });

        string step3 = TenDigitTokenRegex().Replace(step2, match =>
        {
            if (!IsValidSlashlessRodneCislo(match.Value))
            {
                return match.Value;
            }

            localCount++;
            return RedactedIdToken;
        });

        string step4 = SsnOrSnilsRegex().Replace(step3, _ =>
        {
            localCount++;
            return RedactedIdToken;
        });

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.CivilOrMedicalIdentifier);
        }

        return step4;
    }

    private static string ScrubLabeledBirthDates(string input, ref int count, List<PiiRedactionKind> kinds)
    {
        int localCount = 0;
        string result = LabeledBirthDateRegex().Replace(input, match =>
        {
            string label = match.Groups["label"].Value;
            string sep = match.Groups["sep"].Value;
            if (sep.Length == 0
                && !label.EndsWith(':')
                && !label.EndsWith('=')
                && !label.EndsWith('.'))
            {
                return match.Value;
            }

            localCount++;
            return $"{label} {RedactedDobToken}";
        });

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.CivilOrMedicalIdentifier);
        }

        return result;
    }

    private static string ScrubAddresses(string input, ref int count, List<PiiRedactionKind> kinds)
    {
        int localCount = 0;

        string step1 = LabeledAddressHeaderRegex().Replace(input, match =>
        {
            localCount++;
            return $"{match.Groups["label"].Value} {RedactedContactToken}";
        });

        string step2 = StreetAddressInlineRegex().Replace(step1, _ =>
        {
            localCount++;
            return RedactedContactToken;
        });

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.ContactOrAddressOrPath);
        }

        return step2;
    }

    private static string ScrubPhoneNumbers(string input, ref int count, List<PiiRedactionKind> kinds)
    {
        int localCount = 0;
        string result = PhoneNumberRegex().Replace(input, match =>
        {
            string digitsOnly = ExtractDigits(match.Value);
            if (digitsOnly.Length is < 9 or > 15)
            {
                return match.Value;
            }

            localCount++;
            return RedactedContactToken;
        });

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.ContactOrAddressOrPath);
        }

        return result;
    }

    private static string ScrubDemographicNameHeaders(string input, ref int count, List<PiiRedactionKind> kinds)
    {
        int localCount = 0;
        string result = DemographicPatientHeaderRegex().Replace(input, match =>
        {
            string capturedName = match.Groups["name"].Value.Trim();
            if (string.IsNullOrWhiteSpace(capturedName)
                || string.Equals(capturedName, PatientToken, StringComparison.Ordinal))
            {
                return match.Value;
            }

            localCount++;
            return $"{match.Groups["label"].Value} {PatientToken}";
        });

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.PatientName);
        }

        return result;
    }

    private string ScrubKnownPatientNames(
        string input,
        IEnumerable<string>? perCallNames,
        ref int count,
        List<PiiRedactionKind> kinds)
    {
        List<string> orderedCandidates = BuildOrderedNameCandidates(perCallNames);
        if (orderedCandidates.Count == 0)
        {
            return input;
        }

        int localCount = 0;
        string working = input;

        foreach (string candidate in orderedCandidates)
        {
            working = ReplaceCandidateNamePreservingEponyms(working, candidate, ref localCount);
        }

        if (localCount > 0)
        {
            count += localCount;
            RecordKind(kinds, PiiRedactionKind.PatientName);
        }

        return working;
    }

    private List<string> BuildOrderedNameCandidates(IEnumerable<string>? perCallNames)
    {
        var merged = new HashSet<string>(_baselineKnownNames, StringComparer.OrdinalIgnoreCase);
        if (perCallNames is not null)
        {
            foreach (string raw in perCallNames)
            {
                AddNameAndTokens(merged, raw);
            }
        }

        var expandedWithFolded = new HashSet<string>(merged, StringComparer.OrdinalIgnoreCase);
        foreach (string item in merged)
        {
            string folded = FoldDiacritics(item);
            if (folded.Length >= 3)
            {
                expandedWithFolded.Add(folded);
            }
        }

        return expandedWithFolded
            .Where(static s => s.Length >= 2 && !string.Equals(s, PatientToken, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(static s => s.Length)
            .ToList();
    }

    private static string ReplaceCandidateNamePreservingEponyms(string text, string candidate, ref int localCount)
    {
        string escaped = Regex.Escape(candidate);
        string pattern = $@"(?<![\p{{L}}\p{{N}}\[_])(?<hit>{escaped})(?![\p{{L}}\p{{N}}\]_])(?:\s+(?<next>[\p{{L}}-]+))?";
        var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(500));
        int replacements = 0;

        string updated = regex.Replace(text, match =>
        {
            string nextWord = match.Groups["next"].Value;
            if (!string.IsNullOrEmpty(nextWord) && _medicalEponymQualifiers.Contains(nextWord))
            {
                return match.Value;
            }

            replacements++;
            return string.IsNullOrEmpty(nextWord)
                ? PatientToken
                : $"{PatientToken} {nextWord}";
        });

        localCount += replacements;
        return updated;
    }

    private static bool IsValidSlashlessRodneCislo(string digits)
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

    private static string ExtractDigits(string text) =>
        new(text.Where(char.IsAsciiDigit).ToArray());

    private static string FoldDiacritics(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static void RecordKind(List<PiiRedactionKind> kinds, PiiRedactionKind kind)
    {
        if (!kinds.Contains(kind))
        {
            kinds.Add(kind);
        }
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex CanonicalUuidRegex();

    [GeneratedRegex(@"[\p{L}]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex UnicodeWordRegex();

    [GeneratedRegex(@"(?:[A-Za-z]:\\|\\\\[A-Za-z0-9._-]+\\)[^\s""'<>|]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex WindowsOrUncPathRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])/(?:Users|home|srv|var|etc|opt|mnt|Volumes)/[^\s""'<>|]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex UnixFileSystemPathRegex();

    [GeneratedRegex(@"\b[\p{L}\p{N}_.-]{2,80}\.(?:pdf|png|jpg|jpeg|dcm|dicom|hl7)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex DocumentFilenameRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<label>(?:rodn[eé]\s*[cč][ií]slo|\br[cč]\b|[cč][ií]slo\s*poji[sš]t[eě]nce|ssn|social\s+security(?:\s+number)?|mrn|medical\s+record\s+number|снилс|полис\s*омс|серия\s+и\s+номер\s+паспорта)\s*[:=#№]?)\s*[0-9A-Za-z/\-\s]{5,18}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LabeledNationalIdRegex();

    [GeneratedRegex(@"\b[0-9]{2}(?:0[1-9]|1[0-2]|2[1-9]|3[0-2]|5[1-9]|6[0-2]|7[1-9]|8[0-2])(?:0[1-9]|[12][0-9]|3[01])\s*/\s*[0-9]{3,4}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex CzechRodneCisloSlashRegex();

    [GeneratedRegex(@"\b[0-9]{10}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex TenDigitTokenRegex();

    [GeneratedRegex(@"\b(?:[0-9]{3}-[0-9]{2}-[0-9]{4}|[0-9]{3}-[0-9]{3}-[0-9]{3}[\s-][0-9]{2})\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SsnOrSnilsRegex();

    [GeneratedRegex(@"(?<label>(?:adresa(?:\s+bydli[sš]t[eě])?|bydli[sš]t[eě]|street\s+address|home\s+address|адрес(?:\s+проживания)?)\s*:)\s*[^\r\n.;_\[]{3,60}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LabeledAddressHeaderRegex();

    [GeneratedRegex(@"(?:\b[0-9]{1,5}\s+[A-Z][A-Za-z0-9.\s]{2,35}\s+(?:Street|St\.?|Avenue|Ave\.?|Road|Rd\.?|Boulevard|Blvd\.?|Drive|Dr\.?|Lane|Ln\.?|Court|Ct\.?)(?:\s*,?\s*(?:Apt|Suite|Unit|#)\s*[A-Za-z0-9-]+)?|\b(?:ul\.|ulice|n[aá]m\.|n[aá]m[eě]st[ií]|t[rř]\.|t[rř][ií]da)\s+[\p{Lu}][\p{L}0-9.\s-]{2,35}\s+[0-9]{1,5}(?:/[0-9]{1,4})?|\b(?:ул\.|улица|пр-т|проспект|пер\.|переулок|бул\.|бульвар)\s+[\p{IsCyrillic}0-9.\s-]{2,35},?\s*(?:д\.|дом)?\s*[0-9]{1,4}(?:\s*,?\s*(?:кв\.|квартира)\s*[0-9]{1,4})?)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex StreetAddressInlineRegex();

    [GeneratedRegex(@"(?:(?<!\w)\+[1-9][0-9]{0,2}[\s.-]?(?:\([0-9]{2,4}\)[\s.-]?|[0-9]{2,4}[\s.-]?)[0-9]{3}[\s.-]?[0-9]{2,4}(?:[\s.-]?[0-9]{2,4})?|\([0-9]{3}\)\s*[0-9]{3}[\s.-][0-9]{4})", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex PhoneNumberRegex();

    [GeneratedRegex(
        @"(?<![\p{L}\p{N}])(?<label>(?:datum\s+narozen[ií]|narozen(?:[aá]|o|[ií])?(?![\p{L}])|nar\.|date\s+of\s+birth|dob(?![\p{L}\p{N}])|birth\s+date|дата\s+рождения)(?:\s*[:=])?)(?<sep>\s*)(?<dob>\d{4}[-./]\d{1,2}[-./]\d{1,2}|\d{1,2}\.\s*\d{1,2}\.\s*\d{2,4}|\d{1,2}[/-]\d{1,2}[/-]\d{2,4}|\d{1,2}\.?\s+[\p{L}]{3,15}\s+\d{4}|[\p{L}]{3,12}\s+\d{1,2},?\s+\d{4})(?![\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        1000)]
    private static partial Regex LabeledBirthDateRegex();

    [GeneratedRegex(
        @"^(?:(?:MUDr|MVDr|MDDr|MDr|PharmDr|PaedDr|RNDr|PhDr|JUDr|ThDr|Ing|Mgr|Bc|Prof|Doc|Dr|Mr|Mrs|Ms|Miss|Pan[ií]?|Sle[cč]na|Г-н|Г-жа|Гр|Д-р)\.?\s+)+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        1000)]
    private static partial Regex LeadingHonorificPrefixRegex();

    [GeneratedRegex(
        @"(?:\s*,?\s*(?:Ph\.?\s*D\.?|CSc\.?|DrSc\.?|DiS\.?|MBA|MPH|M\.?\s*D\.?|MSc\.?))+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        1000)]
    private static partial Regex PostNominalDegreeRegex();

    [GeneratedRegex(
        @"(?<label>(?i:pacient(?:ka)?|p[rř][ií]jmen[ií](?:\s+a\s+jm[eé]no)?|jm[eé]no(?:\s+a\s+p[rř][ií]jmen[ií])?|patient(?:\s+name)?|full\s+name|фио|пациент(?:ка)?|имя\s+пациента)\s*[:=])\s*(?<name>(?:(?i:MUDr|MVDr|MDDr|MDr|PharmDr|PaedDr|RNDr|PhDr|JUDr|ThDr|Ing|Mgr|Bc|Prof|Doc|Dr|Mr|Mrs|Ms|Miss|Pan[ií]?|Sle[cč]na|Г-н|Г-жа|Гр|Д-р)\.?\s+)*(?:[\p{Lu}][\p{L}'-]+(?:\s+(?!(?i:Narozen(?:[aá]|o|[ií])?\b|Nar\.|Datum\b|DOB\b|Date\b|Birth\b|Rodn[eé]\b|R[CČ]\b|[CČ][ií]slo\b|[CČ]P\b|Poji[sš][tť]ovna\b|Pohlav[ií]\b|Sex\b|Gender\b|V[eě]k\b|Age\b|Tel\b|Telefon\b|Phone\b|Email\b|Adresa\b|Address\b|Evaluate\b|Дата\b|Пол\b|Возраст\b))[\p{Lu}][\p{L}'-]+)?,\s*(?:(?i:MUDr|MVDr|MDDr|MDr|PharmDr|PaedDr|RNDr|PhDr|JUDr|ThDr|Ing|Mgr|Bc|Prof|Doc|Dr|Mr|Mrs|Ms|Miss)\.?\s+)*(?!(?i:Ph\.?\s*D\.?|CSc\.?|DrSc\.?|DiS\.?|MBA|MPH|M\.?\s*D\.?|MSc\.?|Bc\.?|R[CČ]\b|[CČ]P\b|DOB\b|Nar\.|Narozen|Datum|Tel|Telefon|Phone|Email|Adresa|Address|Pohlav[ií]|Sex|Gender|V[eě]k|Age|Дата|Пол|Возраст)\b)(?:[\p{Lu}]\.|[\p{Lu}][\p{L}'-]+)(?:\s+(?!(?i:Narozen(?:[aá]|o|[ií])?\b|Nar\.|Datum\b|DOB\b|Date\b|Birth\b|Rodn[eé]\b|R[CČ]\b|[CČ][ií]slo\b|[CČ]P\b|Poji[sš][tť]ovna\b|Pohlav[ií]\b|Sex\b|Gender\b|V[eě]k\b|Age\b|Tel\b|Telefon\b|Phone\b|Email\b|Adresa\b|Address\b|Evaluate\b|Дата\b|Пол\b|Возраст\b))(?:[\p{Lu}]\.|[\p{Lu}][\p{L}'-]+)){0,2}(?!\s*[:=])|(?:[\p{Lu}]\.|[\p{Lu}][\p{L}'-]+)(?:\s+(?!(?i:Narozen(?:[aá]|o|[ií])?\b|Nar\.|Datum\b|DOB\b|Date\b|Birth\b|Rodn[eé]\b|R[CČ]\b|[CČ][ií]slo\b|[CČ]P\b|Poji[sš][tť]ovna\b|Pohlav[ií]\b|Sex\b|Gender\b|V[eě]k\b|Age\b|Tel\b|Telefon\b|Phone\b|Email\b|Adresa\b|Address\b|Evaluate\b|Дата\b|Пол\b|Возраст\b))(?:(?:de|del|van|von|da|di|al|bin)\s+)?(?:[\p{Lu}]\.|[\p{Lu}][\p{L}'-]+)){0,3})(?:\s*,\s*(?i:Ph\.?\s*D\.?|CSc\.?|DrSc\.?|DiS\.?|MBA|MPH|M\.?\s*D\.?|MSc\.?|Bc\.?))*)",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        1000)]
    private static partial Regex DemographicPatientHeaderRegex();
}
