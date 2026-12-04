using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ingestion;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Ingestion;

/// <summary>
/// Deterministic substring-quote verifier and PII scrubber for clinical prose and Vision-LLM extraction drafts (<c>SPEC-10</c> Section 1.4 &amp; Section 3).
/// Mechanically drops any prose assertion whose <c>quote</c> is not a character-for-character substring of the source text.
/// </summary>
public static class ClinicalProseFactGate
{
    /// <summary>
    /// Closed JSON Schema (<c>additionalProperties: false</c>) for page-scoped clinical prose extraction.
    /// </summary>
    public const string ClosedProseExtractionJsonSchema = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["facts"],
          "properties": {
            "facts": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["kind", "quote", "name", "value", "unit", "polarity"],
                "properties": {
                  "kind": { "type": "string", "enum": ["diagnosis", "medication", "imaging", "followup", "measurement"] },
                  "quote": { "type": "string" },
                  "name": { "type": "string" },
                  "value": { "type": "string" },
                  "unit": { "type": "string" },
                  "polarity": { "type": "string", "enum": ["present", "absent_negated", "resolved", "historical"] }
                }
              }
            }
          }
        }
        """;

    /// <summary>
    /// Verifies exact substring grounding against <paramref name="sourcePageText"/> and scrubs PII before staging.
    /// </summary>
    /// <param name="sourcePageText">Source page text that the model read.</param>
    /// <param name="candidates">Model-returned prose fact candidates.</param>
    /// <param name="patient">Patient profile for deterministic PII scrubbing.</param>
    /// <returns>Verified and PII-scrubbed <see cref="ProseExtractedFactDraft"/> items.</returns>
    public static IReadOnlyList<ProseExtractedFactDraft> VerifyAndScrubProseFacts(
        string sourcePageText,
        IReadOnlyList<ProseExtractedFactDraft> candidates,
        PatientProfile patient)
    {
        ArgumentNullException.ThrowIfNull(sourcePageText);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(patient);

        LlmPromptPiiScrubber scrubber = new(LlmPromptPiiScrubber.ExtractKnownPatientNames(patient));
        List<ProseExtractedFactDraft> accepted = [];
        foreach (ProseExtractedFactDraft c in candidates)
        {
            string quote = (c.VerbatimQuote ?? string.Empty).Trim();
            if (quote.Length < 3 || !sourcePageText.Contains(quote, StringComparison.Ordinal))
            {
                continue;
            }

            string scrubbedQuote = scrubber.Scrub(quote);
            string scrubbedName = scrubber.Scrub(c.NameText).Trim();
            string scrubbedVal = scrubber.Scrub(c.ValueText).Trim();
            if (scrubbedName.Length == 0)
            {
                continue;
            }

            accepted.Add(c with
            {
                VerbatimQuote = scrubbedQuote,
                NameText = scrubbedName,
                ValueText = scrubbedVal,
            });
        }

        return accepted;
    }

    /// <summary>
    /// Scrubs Vision-LLM-extracted table cells through <see cref="LlmPromptPiiScrubber"/> before writing <c>extractions.raw_draft_json</c> (<c>SPEC-10</c> H1).
    /// </summary>
    public static IReadOnlyList<TableExtractedReadingDraft> ScrubVisionTableReadings(
        IReadOnlyList<TableExtractedReadingDraft> candidates,
        PatientProfile patient)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(patient);

        LlmPromptPiiScrubber scrubber = new(LlmPromptPiiScrubber.ExtractKnownPatientNames(patient));
        List<TableExtractedReadingDraft> clean = new(candidates.Count);
        foreach (TableExtractedReadingDraft row in candidates)
        {
            string name = scrubber.Scrub(row.NameText).Trim();
            string val = scrubber.Scrub(row.ValueText).Trim();
            string panel = scrubber.Scrub(row.PanelHeadingText).Trim();
            if (name.Length > 0 && val.Length > 0)
            {
                clean.Add(row with { NameText = name, ValueText = val, PanelHeadingText = panel });
            }
        }

        return clean;
    }
}
