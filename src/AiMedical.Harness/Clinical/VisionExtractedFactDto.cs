using AiMedical.Domain.Ingestion;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Tolerant wire DTO for a clinical prose assertion read from a photographed or scanned medical document.
/// </summary>
/// <param name="Kind">Structured fact category.</param>
/// <param name="VerbatimQuote">Verbatim phrase visible in the document.</param>
/// <param name="NameText">Condition, medication, finding, or follow-up item name.</param>
/// <param name="ValueText">Optional value or dose text.</param>
/// <param name="UnitText">Optional unit text.</param>
/// <param name="Polarity">Assertion polarity (<c>present</c>, <c>absent_negated</c>, <c>resolved</c>, <c>historical</c>).</param>
/// <param name="EventDateIso">Optional date string (<c>YYYY-MM-DD</c> or local date).</param>
/// <param name="PageNumber">1-based page or image index.</param>
public sealed record VisionExtractedFactDto(
    ProseExtractedFactKind Kind,
    string VerbatimQuote,
    string NameText,
    string ValueText,
    string UnitText,
    string Polarity,
    string? EventDateIso = null,
    int PageNumber = 1);
