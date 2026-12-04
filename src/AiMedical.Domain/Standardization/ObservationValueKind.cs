namespace AiMedical.Domain.Standardization;

/// <summary>
/// Typed value classification of an observation (<c>SPEC-09</c> Step 3).
/// </summary>
public enum ObservationValueKind
{
    /// <summary>
    /// Numeric quantity (with optional inequality comparator).
    /// </summary>
    Quantity = 0,

    /// <summary>
    /// Graded ordinal marker (for example <c>1+</c>, <c>++</c>).
    /// </summary>
    Ordinal = 1,

    /// <summary>
    /// Qualitative nominal word (for example <c>negative</c>, <c>отрицательно</c>, <c>negativní</c>).
    /// </summary>
    Nominal = 2,

    /// <summary>
    /// Narrative text finding.
    /// </summary>
    Narrative = 3,

    /// <summary>
    /// Absent or unrecorded value.
    /// </summary>
    Absent = 4,
}
