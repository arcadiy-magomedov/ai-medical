using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;

namespace AiMedical.Storage.Pdf;

/// <summary>
/// Represents a single normalized laboratory row deterministically parsed from a clinical PDF in memory.
/// </summary>
/// <param name="RawAnalyteLabel">Verbatim analyte label printed on the PDF.</param>
/// <param name="ValueComparator">Relational comparator (<c>=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, or <c>&gt;=</c>).</param>
/// <param name="NumericValueRaw">Parsed raw decimal value before unit canonicalization.</param>
/// <param name="RawUnit">Verbatim unit printed on the PDF (for example, <c>mmol/l</c> or <c>ukat/l</c>).</param>
/// <param name="NumericValueCanonical">Unit-harmonized canonical decimal value.</param>
/// <param name="CanonicalUnit">Normalized case-sensitive <see cref="UcumUnit"/> when recognized.</param>
/// <param name="QualitativeValue">Optional qualitative value when non-numeric.</param>
/// <param name="ReferenceRangeLowRaw">Optional lower reference bound printed on the report.</param>
/// <param name="ReferenceRangeHighRaw">Optional upper reference bound printed on the report.</param>
/// <param name="ReferenceRangeLowCanonical">Optional lower reference bound converted to <paramref name="CanonicalUnit"/>.</param>
/// <param name="ReferenceRangeHighCanonical">Optional upper reference bound converted to <paramref name="CanonicalUnit"/>.</param>
/// <param name="ReferenceRangeRawText">Optional verbatim reference interval string.</param>
/// <param name="PrintedAbnormalFlag">Optional printed abnormality flag.</param>
/// <param name="CatalogMatch">Optional matched <see cref="AnalyteCatalogMatch"/> from <see cref="ILoincRxNormCatalog"/>.</param>
public sealed record ExtractedPdfLabRow(
    string RawAnalyteLabel,
    string ValueComparator,
    decimal? NumericValueRaw,
    string? RawUnit,
    decimal? NumericValueCanonical,
    UcumUnit? CanonicalUnit,
    string? QualitativeValue,
    decimal? ReferenceRangeLowRaw,
    decimal? ReferenceRangeHighRaw,
    decimal? ReferenceRangeLowCanonical,
    decimal? ReferenceRangeHighCanonical,
    string? ReferenceRangeRawText,
    LabAbnormalityClassification? PrintedAbnormalFlag,
    AnalyteCatalogMatch? CatalogMatch);
