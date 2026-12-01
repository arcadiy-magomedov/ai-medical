using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.ReferenceRanges;

/// <summary>
/// Input parameters for deterministic laboratory reference-interval and panic-threshold evaluation.
/// </summary>
/// <param name="LoincCode">Optional mapped <see cref="AiMedical.Domain.Primitives.LoincCode"/>.</param>
/// <param name="NumericValue">Numeric laboratory value (<see cref="decimal"/>) when quantitative.</param>
/// <param name="Unit">Unit string associated with <paramref name="NumericValue"/>.</param>
/// <param name="AgeAtObservation">Patient's exact chronological age on specimen collection date.</param>
/// <param name="SexAtBirth">Patient's biological sex recorded at birth.</param>
/// <param name="LabReferenceLow">Optional lab-printed lower reference bound.</param>
/// <param name="LabReferenceHigh">Optional lab-printed upper reference bound.</param>
/// <param name="LabReferenceUnit">Optional unit for lab-printed bounds (defaults to <paramref name="Unit"/> when omitted).</param>
/// <param name="ValueComparator">Relational comparator (<c>=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, or <c>&gt;=</c>).</param>
/// <param name="QualitativeValue">Optional qualitative result string for non-numeric assays.</param>
public sealed record ReferenceIntervalEvaluationInput(
    LoincCode? LoincCode,
    decimal? NumericValue,
    string? Unit,
    ExactClinicalAge AgeAtObservation,
    SexAtBirth SexAtBirth,
    decimal? LabReferenceLow = null,
    decimal? LabReferenceHigh = null,
    string? LabReferenceUnit = null,
    string ValueComparator = "=",
    string? QualitativeValue = null);
