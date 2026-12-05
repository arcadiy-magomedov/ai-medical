using System.Text.RegularExpressions;
using AiMedical.Domain.Ingestion;

namespace AiMedical.Harness.Ingestion;

/// <summary>
/// Deterministic negation-aware free-text health journal validator ported from <c>mirobody/collect/sentence.py</c> (<c>SPEC-10</c> Section 4).
/// Enforces exact substring quote verification, third-person/hypothetical rejection, multilingual (<c>EN</c>/<c>RU</c>/<c>CS</c>) negation locking,
/// <c>148/94</c> BP compound splitting, and <c>stopped</c> medication handling.
/// </summary>
public static partial class JournalSentenceValidator
{
    /// <summary>
    /// Closed two-level JSON Schema (<c>additionalProperties: false</c>) for free-text journal sentence splitting.
    /// </summary>
    public const string ClosedJournalResponseJsonSchema = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["entries"],
          "properties": {
            "entries": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["quote", "kind", "name", "value", "unit", "assertion", "subject", "dose", "schedule"],
                "properties": {
                  "quote": { "type": "string" },
                  "kind": { "type": "string", "enum": ["measurement", "symptom", "condition", "medication", "other"] },
                  "name": { "type": "string" },
                  "value": { "type": "string" },
                  "unit": { "type": "string" },
                  "assertion": { "type": "string", "enum": ["present", "negated", "hypothetical", "stopped"] },
                  "subject": { "type": "string", "enum": ["self", "other"] },
                  "dose": { "type": "string" },
                  "schedule": { "type": "string" }
                }
              }
            }
          }
        }
        """;

    /// <summary>
    /// Validates model-proposed journal entries against the original user message before any vault write.
    /// </summary>
    /// <param name="userMessage">Verbatim user chat message.</param>
    /// <param name="candidates">Model-emitted raw entry candidates.</param>
    /// <returns>Deterministic <see cref="ValidatedJournalEntry"/> outcomes (including rejected audit entries and split BP pairs).</returns>
    public static IReadOnlyList<ValidatedJournalEntry> ValidateEntries(
        string userMessage,
        IReadOnlyList<JournalRawEntryCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(userMessage);
        ArgumentNullException.ThrowIfNull(candidates);

        List<ValidatedJournalEntry> results = [];
        foreach (JournalRawEntryCandidate raw in candidates)
        {
            ValidateSingleCandidate(userMessage, raw, results);
        }

        return results;
    }

    private static void ValidateSingleCandidate(
        string userMessage,
        JournalRawEntryCandidate raw,
        List<ValidatedJournalEntry> sink)
    {
        string quote = (raw.Quote ?? string.Empty).Trim();
        if (quote.Length == 0 || !userMessage.Contains(quote, StringComparison.Ordinal))
        {
            sink.Add(Reject("not_in_sentence", quote, raw.Name));
            return;
        }

        if (!TryMapKind(raw.Kind, out JournalEntryKind kind))
        {
            sink.Add(Reject("unclear", quote, raw.Name));
            return;
        }

        if (!string.Equals(raw.Subject, "self", StringComparison.Ordinal) || ThirdPersonCueRegex().IsMatch(quote))
        {
            sink.Add(Reject("someone_else", quote, raw.Name));
            return;
        }

        if (string.Equals(raw.Assertion, "hypothetical", StringComparison.Ordinal) || HypotheticalCueRegex().IsMatch(quote))
        {
            sink.Add(Reject("hypothetical", quote, raw.Name));
            return;
        }

        string name = (raw.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > 200)
        {
            sink.Add(Reject("unclear", quote, name));
            return;
        }

        bool isNegated = string.Equals(raw.Assertion, "negated", StringComparison.Ordinal) || NegationCueRegex().IsMatch(quote);
        string polarity = isNegated ? "absent_negated" : "present";

        if (kind == JournalEntryKind.Measurement)
        {
            EmitValidatedMeasurement(quote, name, raw.Value, raw.Unit, polarity, sink);
            return;
        }

        bool isStoppedMed = kind == JournalEntryKind.Medication
            && (string.Equals(raw.Assertion, "stopped", StringComparison.Ordinal) || StoppedMedicationCueRegex().IsMatch(quote));

        sink.Add(new ValidatedJournalEntry(
            IsAccepted: true,
            SkipReasonCode: string.Empty,
            Kind: kind,
            VerbatimQuote: quote,
            NameText: name,
            ValueText: string.Empty,
            UnitText: string.Empty,
            AssertionPolarity: isStoppedMed ? "resolved" : polarity,
            DoseText: (raw.DoseText ?? string.Empty).Trim(),
            ScheduleText: (raw.ScheduleText ?? string.Empty).Trim(),
            ClosesActiveMedication: isStoppedMed));
    }

    private static void EmitValidatedMeasurement(
        string quote,
        string name,
        string rawVal,
        string rawUnit,
        string polarity,
        List<ValidatedJournalEntry> sink)
    {
        string val = (rawVal ?? string.Empty).Trim();
        Match bp = BpPairValueRegex().Match(val);
        if (!bp.Success)
        {
            bp = BpPairInQuoteRegex().Match(quote);
        }

        if (bp.Success && BpNameCueRegex().IsMatch($"{name} {quote}"))
        {
            string unit = string.IsNullOrWhiteSpace(rawUnit) ? "mm[Hg]" : rawUnit.Trim();
            sink.Add(new ValidatedJournalEntry(true, string.Empty, JournalEntryKind.Measurement, quote, "Systolic blood pressure", bp.Groups["sys"].Value, unit, polarity));
            sink.Add(new ValidatedJournalEntry(true, string.Empty, JournalEntryKind.Measurement, quote, "Diastolic blood pressure", bp.Groups["dia"].Value, unit, polarity));
            return;
        }

        if (!StartsWithNumberRegex().IsMatch(val))
        {
            sink.Add(Reject("no_value", quote, name));
            return;
        }

        sink.Add(new ValidatedJournalEntry(true, string.Empty, JournalEntryKind.Measurement, quote, name, val, (rawUnit ?? string.Empty).Trim(), polarity));
    }

    private static bool TryMapKind(string? raw, out JournalEntryKind kind)
    {
        switch (raw)
        {
            case "measurement":
                kind = JournalEntryKind.Measurement;
                return true;
            case "symptom":
                kind = JournalEntryKind.Symptom;
                return true;
            case "condition":
                kind = JournalEntryKind.Condition;
                return true;
            case "medication":
                kind = JournalEntryKind.Medication;
                return true;
            case "other":
                kind = JournalEntryKind.Other;
                return true;
            default:
                kind = JournalEntryKind.Other;
                return false;
        }
    }

    private static ValidatedJournalEntry Reject(string code, string quote, string? name) =>
        new(false, code, JournalEntryKind.Other, quote, name ?? string.Empty, string.Empty, string.Empty, string.Empty);

    [GeneratedRegex(@"(?:\bno\b|\bnot\b|\bwithout\b|\bdenies\b|\bdenied\b|n't\b|\bнет\b|\bне\b|\bбез\b|отрицает|\bne\b|\bbez\b|nem[aá]m|pop[ií]r[aá])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NegationCueRegex();

    [GeneratedRegex(@"(?:\bmy\s+(?:mom|mother|dad|father|wife|husband|friend|brother|sister)\b|(?:у\s+)?(?:мам[ыа]|пап[ыа]|муж[а]?|жен[ыа]|брат[а]?|сестр[ыа])\b|m[aá]ma\s+m[aá]|t[aá]ta\s+m[aá])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ThirdPersonCueRegex();

    [GeneratedRegex(@"(?:\bworried\s+it\s+might\b|\bafraid\s+of\b|\bwhat\s+if\b|боюсь\s*,?\s*что|вдруг\s+это|boj[ií]m\s+se\s*,?\s*[zž]e)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HypotheticalCueRegex();

    [GeneratedRegex(@"(?:\bstopped\b|\bquit\b|\bdiscontinued\b|перестал[аи]?\s+(?:пить|принимать)|отменил[аи]?|бросил[аи]?|vysadil[ao]?|p[rř]estal[ao]?\s+br[aá]t)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StoppedMedicationCueRegex();

    [GeneratedRegex(@"^(?<sys>\d{2,3})\s*/\s*(?<dia>\d{2,3})$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BpPairValueRegex();

    [GeneratedRegex(@"\b(?<sys>\d{2,3})\s*/\s*(?<dia>\d{2,3})\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BpPairInQuoteRegex();

    [GeneratedRegex(@"(?:blood\s*pressure|\bbp\b|давлени[ея]|\bад\b|tlak)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BpNameCueRegex();

    [GeneratedRegex(@"^\s*[<>≤≥]=?\s*[-+]?\d", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StartsWithNumberRegex();
}
