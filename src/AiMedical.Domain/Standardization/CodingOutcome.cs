namespace AiMedical.Domain.Standardization;

/// <summary>
/// Deterministic coding decision outcome (<c>SPEC-09</c> Section 3).
/// </summary>
public enum CodingOutcome
{
    /// <summary>
    /// Unambiguously mapped to a canonical <c>LOINC</c> or <c>ICPC-3</c> code.
    /// </summary>
    Coded = 0,

    /// <summary>
    /// Held in an isolated <c>local:</c> series awaiting user confirmation (for example unknown spelling, unit conflict, or two-analyte seam).
    /// </summary>
    NeedsInput = 1,

    /// <summary>
    /// Deliberately refused from coding (for example broad panel/category header <c>!category</c> or free-text note).
    /// </summary>
    Refused = 2,
}
