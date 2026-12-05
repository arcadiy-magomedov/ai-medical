namespace AiMedical.Domain.Standardization;

/// <summary>
/// Active observation row projected from <c>v_active_observations</c> in <c>medical.db</c> (<c>SPEC-09</c>).
/// </summary>
/// <param name="ObservationId">Canonical UUIDv7 observation identifier (<c>obs:&lt;id&gt;</c>).</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="LineageRootId">Root UUIDv7 of the linear amendment chain.</param>
/// <param name="RevisionSeq">1-based revision sequence number.</param>
/// <param name="SourceDocumentId">Optional source document UUIDv7 identifier.</param>
/// <param name="SourcePageNumber">Optional 1-based page number in source document.</param>
/// <param name="Kind">Observation kind.</param>
/// <param name="Modality">Capture modality (<c>lab_report</c>, <c>clinical_note_prose</c>, <c>self_reported</c>, <c>manual</c>).</param>
/// <param name="PanelHeadingText">Section heading under which the observation appeared.</param>
/// <param name="ObservedAtUtc">UTC observation timestamp.</param>
/// <param name="LocalDate">Canonical <c>YYYY-MM-DD</c> local date.</param>
/// <param name="NameText">Verbatim printed name.</param>
/// <param name="ValueText">Verbatim printed value.</param>
/// <param name="UnitText">Verbatim printed unit.</param>
/// <param name="RefRangeText">Verbatim printed reference range.</param>
/// <param name="PrintedFlagText">Verbatim printed flag.</param>
/// <param name="SpecimenText">Verbatim specimen text.</param>
/// <param name="NameKey">Folded lexical lookup key.</param>
/// <param name="ValueKind">Parsed value kind.</param>
/// <param name="Comparator">Inequality comparator (<c>""</c>, <c>"&lt;"</c>, <c>"&lt;="</c>, <c>"&gt;"</c>, <c>"&gt;="</c>).</param>
/// <param name="NumericValue">Parsed decimal value on printed scale.</param>
/// <param name="UnitUcum">Normalized printed UCUM unit.</param>
/// <param name="CanonicalValue">Numeric value converted to the canonical unit of <paramref name="SeriesId"/>.</param>
/// <param name="CanonicalUnitUcum">Canonical UCUM unit of <paramref name="SeriesId"/>.</param>
/// <param name="CanonicalRefLow">Converted lower reference bound.</param>
/// <param name="CanonicalRefHigh">Converted upper reference bound.</param>
/// <param name="ComputedFlag">Deterministic range flag (<c>""</c>, <c>"N"</c>, <c>"L"</c>, <c>"LL"</c>, <c>"H"</c>, <c>"HH"</c>).</param>
/// <param name="AssertionPolarity">Assertion polarity (<c>present</c>, <c>absent_negated</c>, <c>resolved</c>, <c>historical</c>).</param>
/// <param name="CodingOutcome">Coding outcome (<c>coded</c>, <c>needs_input</c>, <c>refused</c>).</param>
/// <param name="CodeSystem">Code system (<c>loinc</c>, <c>icpc3</c>, <c>local</c>).</param>
/// <param name="CodeValue">Code value.</param>
/// <param name="DisplayNameEn">Canonical English display name.</param>
/// <param name="SeriesId">Unified longitudinal series identifier.</param>
/// <param name="MethodEquivalenceKey">Assay method comparability partition key.</param>
/// <param name="BundleVersion">Terminology bundle stamp.</param>
public sealed record ActiveSeriesObservationRecord(
    Guid ObservationId,
    Guid PatientId,
    Guid LineageRootId,
    int RevisionSeq,
    Guid? SourceDocumentId,
    int? SourcePageNumber,
    ObservationKind Kind,
    string Modality,
    string PanelHeadingText,
    DateTimeOffset ObservedAtUtc,
    DateOnly LocalDate,
    string NameText,
    string ValueText,
    string UnitText,
    string RefRangeText,
    string PrintedFlagText,
    string SpecimenText,
    string NameKey,
    ObservationValueKind ValueKind,
    string Comparator,
    decimal? NumericValue,
    string UnitUcum,
    decimal? CanonicalValue,
    string CanonicalUnitUcum,
    decimal? CanonicalRefLow,
    decimal? CanonicalRefHigh,
    string ComputedFlag,
    string AssertionPolarity,
    CodingOutcome CodingOutcome,
    string CodeSystem,
    string CodeValue,
    string DisplayNameEn,
    string SeriesId,
    string MethodEquivalenceKey,
    string BundleVersion);
