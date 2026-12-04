namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Verbatim-quoted clinical prose fact verified against source page text (<c>SPEC-10</c> Section 3).
/// </summary>
/// <param name="Kind">Entity class.</param>
/// <param name="VerbatimQuote">Exact character-for-character substring from source page.</param>
/// <param name="NameText">Entity or indicator name as written.</param>
/// <param name="ValueText">Optional value or dose text.</param>
/// <param name="UnitText">Optional unit text.</param>
/// <param name="Polarity">Assertion polarity (<c>present</c>, <c>absent_negated</c>, <c>resolved</c>, <c>historical</c>).</param>
/// <param name="EventDate">Optional event date.</param>
/// <param name="PageNumber">1-based page number.</param>
public sealed record ProseExtractedFactDraft(
    ProseExtractedFactKind Kind,
    string VerbatimQuote,
    string NameText,
    string ValueText,
    string UnitText,
    string Polarity,
    DateOnly? EventDate = null,
    int PageNumber = 1);
