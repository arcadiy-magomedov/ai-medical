namespace AiMedical.Storage.Pdf;

/// <summary>
/// Input row specification for generating a synthetic non-PHI clinical laboratory PDF in memory.
/// </summary>
/// <param name="AnalyteLabel">Localized analyte label (for example, <c>S_Glukóza</c>, <c>Креатинин</c>, or <c>Creatinine</c>).</param>
/// <param name="FormattedValue">Formatted numeric or comparator value (for example, <c>6,1</c> or <c>&lt; 0,5</c>).</param>
/// <param name="Unit">Printed unit string (for example, <c>mmol/l</c>, <c>ukat/l</c>, <c>мкмоль/л</c>).</param>
/// <param name="ReferenceInterval">Optional printed reference interval (for example, <c>3,9 - 5,6</c>).</param>
/// <param name="AbnormalFlag">Optional printed abnormal flag (for example, <c>H</c> or <c>L</c>).</param>
public sealed record SyntheticLabPdfRowSpec(
    string AnalyteLabel,
    string FormattedValue,
    string Unit,
    string? ReferenceInterval = null,
    string? AbnormalFlag = null);
