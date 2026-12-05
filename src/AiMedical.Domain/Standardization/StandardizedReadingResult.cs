namespace AiMedical.Domain.Standardization;

/// <summary>
/// Deterministic result of the 8-stage standardization pipeline (<c>SPEC-09</c>).
/// </summary>
/// <param name="IsQualityAccepted">False when rejected by the date/percentage/finite-value quality gate.</param>
/// <param name="QualityRejectionCode">Non-empty rejection code when <paramref name="IsQualityAccepted"/> is <see langword="false"/>.</param>
/// <param name="NameText">Verbatim printed name.</param>
/// <param name="NameKey">Folded deterministic lexical lookup key.</param>
/// <param name="ValueKind">Parsed <see cref="ObservationValueKind"/>.</param>
/// <param name="Comparator">Inequality comparator (<c>""</c>, <c>"&lt;"</c>, <c>"&lt;="</c>, <c>"&gt;"</c>, <c>"&gt;="</c>).</param>
/// <param name="NumericValue">Parsed decimal value on printed scale, if numeric.</param>
/// <param name="ValueDecimalText">Exact invariant decimal text on printed scale.</param>
/// <param name="UnitText">Verbatim printed unit.</param>
/// <param name="NormalizedUcumUnit">Repaired and validated UCUM unit string (<c>""</c> when absent or unrecognized).</param>
/// <param name="Outcome">Deterministic <see cref="CodingOutcome"/>.</param>
/// <param name="CodeSystem">Vocabulary identifier (<c>"loinc"</c>, <c>"icpc3"</c>, or <c>"local"</c>).</param>
/// <param name="CodeValue">Resolved LOINC or ICPC-3 code (<c>""</c> when uncoded).</param>
/// <param name="DisplayNameEn">Canonical English display name (<c>""</c> when uncoded).</param>
/// <param name="SeriesId">Unified longitudinal series key (<c>loinc:...</c>, <c>icpc3:...</c>, or <c>local:...</c>).</param>
/// <param name="MethodEquivalenceKey">Assay method comparability partition key (<c>SPEC-10</c> H19).</param>
/// <param name="CanonicalValue">Numeric value converted into the canonical SI unit of <paramref name="SeriesId"/> via dimensional or molar bridge.</param>
/// <param name="CanonicalUnitUcum">Canonical UCUM unit of <paramref name="SeriesId"/>.</param>
/// <param name="CanonicalRefLow">Converted lower reference bound in <paramref name="CanonicalUnitUcum"/>.</param>
/// <param name="CanonicalRefHigh">Converted upper reference bound in <paramref name="CanonicalUnitUcum"/>.</param>
/// <param name="ComputedFlag">Deterministic comparison flag (<c>""</c>, <c>"N"</c>, <c>"L"</c>, <c>"H"</c>).</param>
/// <param name="ReasonKind">Machine-readable abstention/refusal reason code when not <see cref="CodingOutcome.Coded"/>.</param>
/// <param name="ReasonDetail">Human-readable abstention diagnostic.</param>
/// <param name="DecidedByRule">Rule identifier that produced the coding decision.</param>
/// <param name="BundleVersion">Stamped terminology bundle version.</param>
public sealed record StandardizedReadingResult(
    bool IsQualityAccepted,
    string QualityRejectionCode,
    string NameText,
    string NameKey,
    ObservationValueKind ValueKind,
    string Comparator,
    decimal? NumericValue,
    string? ValueDecimalText,
    string UnitText,
    string NormalizedUcumUnit,
    CodingOutcome Outcome,
    string CodeSystem,
    string CodeValue,
    string DisplayNameEn,
    string SeriesId,
    string MethodEquivalenceKey,
    decimal? CanonicalValue,
    string CanonicalUnitUcum,
    decimal? CanonicalRefLow,
    decimal? CanonicalRefHigh,
    string ComputedFlag,
    string ReasonKind,
    string ReasonDetail,
    string DecidedByRule,
    string BundleVersion);
