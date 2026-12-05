namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Deterministic reading draft extracted from a structured laboratory grid by <c>TableRuleExtractor</c> (<c>SPEC-10</c> Section 2.1).
/// </summary>
/// <param name="PageNumber">1-based page number.</param>
/// <param name="RowIndex">0-based row index on page.</param>
/// <param name="PanelHeadingText">Active section or panel heading.</param>
/// <param name="NameText">Verbatim printed indicator name.</param>
/// <param name="ValueText">Verbatim printed result value.</param>
/// <param name="UnitText">Verbatim printed unit.</param>
/// <param name="RefRangeText">Verbatim printed reference range.</param>
/// <param name="PrintedFlagText">Verbatim printed abnormal flag.</param>
/// <param name="RowDate">Optional per-row specimen date.</param>
/// <param name="SplitFromBloodPressurePair">Whether split from a <c>120/80</c> compound BP cell.</param>
public sealed record TableExtractedReadingDraft(
    int PageNumber,
    int RowIndex,
    string PanelHeadingText,
    string NameText,
    string ValueText,
    string UnitText,
    string RefRangeText,
    string PrintedFlagText,
    DateOnly? RowDate = null,
    bool SplitFromBloodPressurePair = false);
