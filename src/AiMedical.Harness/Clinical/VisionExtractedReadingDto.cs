namespace AiMedical.Harness.Clinical;

/// <summary>
/// Tolerant wire DTO for a quantitative or qualitative reading read from a photographed/scanned report or home device screen.
/// </summary>
/// <param name="PageNumber">1-based page or image index.</param>
/// <param name="PanelHeadingText">Optional panel/section heading.</param>
/// <param name="NameText">Verbatim printed indicator or vital name.</param>
/// <param name="ValueText">Verbatim printed result value.</param>
/// <param name="UnitText">Verbatim printed unit.</param>
/// <param name="RefRangeText">Verbatim printed reference range.</param>
/// <param name="PrintedFlagText">Verbatim printed abnormal flag.</param>
/// <param name="RowDateIso">Optional row date string (<c>YYYY-MM-DD</c> or local date).</param>
public sealed record VisionExtractedReadingDto(
    int PageNumber,
    string PanelHeadingText,
    string NameText,
    string ValueText,
    string UnitText,
    string RefRangeText,
    string PrintedFlagText,
    string? RowDateIso = null);
