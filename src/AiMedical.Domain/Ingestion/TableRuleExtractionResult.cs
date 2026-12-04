namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Result of running deterministic <c>TableRuleExtractor</c> over one or more document pages (<c>SPEC-10</c> Section 2).
/// </summary>
/// <param name="Readings">Extracted structured readings.</param>
/// <param name="DetectedSpecimenDate">Detected specimen collection or report date (excluding birth dates).</param>
/// <param name="RemainderProseText">Non-table narrative prose framed with an explicit remainder header for prose extraction.</param>
public sealed record TableRuleExtractionResult(
    IReadOnlyList<TableExtractedReadingDraft> Readings,
    DateOnly? DetectedSpecimenDate,
    string RemainderProseText);
