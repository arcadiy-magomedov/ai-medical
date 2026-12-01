using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents a LOINC- and UCUM-normalized laboratory observation stored in <c>medical.db.lab_observations</c>.
/// </summary>
/// <param name="ObservationId">Canonical UUIDv7 observation identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="DocumentId">Optional source clinical document UUIDv7 identifier.</param>
/// <param name="SpecimenCollectedAtUtc">Specimen collection UTC timestamp used to compute <c>ObservationAge</c>.</param>
/// <param name="LoincCode">Canonical <see cref="Primitives.LoincCode"/> when mapped.</param>
/// <param name="LoincMappingStatus">LOINC mapping confidence status.</param>
/// <param name="CanonicalAnalyteNameEn">Canonical English analyte name.</param>
/// <param name="RawAnalyteName">Verbatim analyte label printed on the source report (for example, Czech <c>S_Alkalická fosfatáza</c>).</param>
/// <param name="SpecimenMatrix">Biological specimen matrix.</param>
/// <param name="FastingStatus">Documented fasting status.</param>
/// <param name="AssayMethodology">Optional assay methodology.</param>
/// <param name="ValueComparator">Relational comparator (<c>=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, or <c>&gt;=</c>).</param>
/// <param name="NumericValueRaw">Verbatim numeric value before unit conversion.</param>
/// <param name="RawUnit">Verbatim unit printed on the source report.</param>
/// <param name="NumericValueCanonical">Deterministically unit-converted canonical value.</param>
/// <param name="CanonicalUcumUnit">Case-sensitive canonical <see cref="UcumUnit"/>.</param>
/// <param name="QualitativeValue">Qualitative text value for non-numeric assays.</param>
/// <param name="LabReferenceRangeLow">Lab-printed lower reference bound converted to <paramref name="CanonicalUcumUnit"/>.</param>
/// <param name="LabReferenceRangeHigh">Lab-printed upper reference bound converted to <paramref name="CanonicalUcumUnit"/>.</param>
/// <param name="LabReferenceRangeRawText">Verbatim printed reference range text.</param>
/// <param name="LabPrintedAbnormalFlag">Optional abnormality classification printed by the originating laboratory.</param>
/// <param name="EvaluatedAbnormalFlag">Deterministic abnormality classification evaluated by <c>AiMedical.ClinicalEngine</c>.</param>
/// <param name="EffectiveReferenceRangeLow">Effective lower reference bound applied during evaluation.</param>
/// <param name="EffectiveReferenceRangeHigh">Effective upper reference bound applied during evaluation.</param>
/// <param name="ReferenceRangeSource">Provenance of the effective reference interval.</param>
/// <param name="AgeDaysAtObservation">Exact patient age in days on <paramref name="SpecimenCollectedAtUtc"/>.</param>
/// <param name="ClinicalModeAtObservation">Pediatric vs Adult clinical mode on <paramref name="SpecimenCollectedAtUtc"/>.</param>
/// <param name="ExtractionConfidence">Extraction confidence in <c>[0.0m, 1.0m]</c>.</param>
/// <param name="CreatedAtUtc">UTC persistence timestamp.</param>
public sealed record LabObservationRecord(
    Guid ObservationId,
    Guid PatientId,
    Guid? DocumentId,
    DateTimeOffset SpecimenCollectedAtUtc,
    LoincCode? LoincCode,
    LoincMappingStatus LoincMappingStatus,
    string? CanonicalAnalyteNameEn,
    string RawAnalyteName,
    SpecimenMatrix SpecimenMatrix,
    FastingStatus FastingStatus,
    AssayMethodology? AssayMethodology,
    string ValueComparator,
    decimal? NumericValueRaw,
    string? RawUnit,
    decimal? NumericValueCanonical,
    UcumUnit? CanonicalUcumUnit,
    string? QualitativeValue,
    decimal? LabReferenceRangeLow,
    decimal? LabReferenceRangeHigh,
    string? LabReferenceRangeRawText,
    LabAbnormalityClassification? LabPrintedAbnormalFlag,
    LabAbnormalityClassification EvaluatedAbnormalFlag,
    decimal? EffectiveReferenceRangeLow,
    decimal? EffectiveReferenceRangeHigh,
    ReferenceRangeSource ReferenceRangeSource,
    int AgeDaysAtObservation,
    ClinicalMode ClinicalModeAtObservation,
    decimal ExtractionConfidence,
    DateTimeOffset CreatedAtUtc);
