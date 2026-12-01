using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Storage.Pdf;

/// <summary>
/// Result of pure-BCL in-memory clinical PDF extraction with automatic national-ID redaction.
/// </summary>
/// <param name="ExtractedHeaderName">Optional patient name extracted from the report header.</param>
/// <param name="ExtractedHeaderDateOfBirth">Optional patient DateOfBirth extracted from the header (or decoded from a redacted birth number).</param>
/// <param name="WasBirthDateDerivedFromNationalId">True when <paramref name="ExtractedHeaderDateOfBirth"/> was decoded from a redacted national ID.</param>
/// <param name="NationalIdentifierRedacted">True when at least one national/birth identifier was detected and scrubbed.</param>
/// <param name="DetectedLanguageTag">Detected BCP-47 document language tag (<c>cs-CZ</c>, <c>ru-RU</c>, or <c>en-US</c>).</param>
/// <param name="SourceFacilityName">Optional laboratory or clinic header name.</param>
/// <param name="SpecimenCollectedAtUtc">Optional specimen collection timestamp.</param>
/// <param name="RedactedLines">Extracted logical lines with national identifiers replaced by <c>[REDACTED_NATIONAL_ID]</c>.</param>
/// <param name="RedactedFullText">Joined redacted text safe from national-ID leakage.</param>
/// <param name="LabRows">Structured laboratory rows parsed from the document.</param>
public sealed record ExtractedClinicalPdfDocument(
    string? ExtractedHeaderName,
    DateOnly? ExtractedHeaderDateOfBirth,
    bool WasBirthDateDerivedFromNationalId,
    bool NationalIdentifierRedacted,
    string DetectedLanguageTag,
    string? SourceFacilityName,
    DateTimeOffset? SpecimenCollectedAtUtc,
    IReadOnlyList<string> RedactedLines,
    string RedactedFullText,
    IReadOnlyList<ExtractedPdfLabRow> LabRows)
{
    /// <summary>
    /// Converts extracted <see cref="LabRows"/> into domain <see cref="LabObservationRecord"/> rows for a verified patient.
    /// </summary>
    /// <param name="patientId">Verified patient UUIDv7 identifier.</param>
    /// <param name="documentId">Optional source clinical document UUIDv7 identifier.</param>
    /// <param name="patientDateOfBirth">Verified patient DateOfBirth used to compute exact <c>ObservationAge</c>.</param>
    /// <param name="fallbackTimestampUtc">Fallback specimen/ingestion timestamp when <see cref="SpecimenCollectedAtUtc"/> is absent.</param>
    /// <returns>List of <see cref="LabObservationRecord"/> instances ready for vault commit.</returns>
    public IReadOnlyList<LabObservationRecord> ToLabObservationRecords(
        Guid patientId,
        Guid? documentId,
        DateOnly patientDateOfBirth,
        DateTimeOffset fallbackTimestampUtc)
    {
        DateTimeOffset specimenUtc = SpecimenCollectedAtUtc ?? fallbackTimestampUtc;
        DateOnly obsDate = DateOnly.FromDateTime(specimenUtc.UtcDateTime);
        ExactClinicalAge obsAge = obsDate >= patientDateOfBirth
            ? ExactClinicalAge.FromBirthDate(patientDateOfBirth, obsDate)
            : new ExactClinicalAge(0, 0, 0, 0, PediatricStratum.Neonate);

        List<LabObservationRecord> records = new(LabRows.Count);
        foreach (ExtractedPdfLabRow row in LabRows)
        {
            if ((row.NumericValueCanonical is null || row.CanonicalUnit is null) && string.IsNullOrWhiteSpace(row.QualitativeValue))
            {
                continue;
            }

            records.Add(CreateObservationRecord(row, patientId, documentId, specimenUtc, obsAge, fallbackTimestampUtc));
        }

        return records;
    }

    private static LabObservationRecord CreateObservationRecord(
        ExtractedPdfLabRow row,
        Guid patientId,
        Guid? documentId,
        DateTimeOffset specimenUtc,
        ExactClinicalAge obsAge,
        DateTimeOffset createdAtUtc)
    {
        LabAbnormalityClassification evaluatedFlag = EvaluateFlag(
            row.ValueComparator,
            row.NumericValueCanonical,
            row.ReferenceRangeLowCanonical,
            row.ReferenceRangeHighCanonical,
            row.PrintedAbnormalFlag);

        ReferenceRangeSource rangeSource = row.ReferenceRangeLowCanonical.HasValue || row.ReferenceRangeHighCanonical.HasValue
            ? ReferenceRangeSource.LabPrinted
            : ReferenceRangeSource.QualitativeOrUnbounded;

        return new LabObservationRecord(
            ObservationId: UuidV7.NewUuidV7(createdAtUtc),
            PatientId: patientId,
            DocumentId: documentId,
            SpecimenCollectedAtUtc: specimenUtc,
            LoincCode: row.CatalogMatch?.LoincCode,
            LoincMappingStatus: row.CatalogMatch?.MappingStatus ?? LoincMappingStatus.UnmappedLocal,
            CanonicalAnalyteNameEn: row.CatalogMatch?.CanonicalNameEn,
            RawAnalyteName: row.RawAnalyteLabel,
            SpecimenMatrix: row.CatalogMatch?.SpecimenMatrix ?? SpecimenMatrix.SerumOrPlasma,
            FastingStatus: FastingStatus.Unknown,
            AssayMethodology: null,
            ValueComparator: row.ValueComparator,
            NumericValueRaw: row.NumericValueRaw,
            RawUnit: row.RawUnit,
            NumericValueCanonical: row.NumericValueCanonical,
            CanonicalUcumUnit: row.CanonicalUnit,
            QualitativeValue: row.QualitativeValue,
            LabReferenceRangeLow: row.ReferenceRangeLowCanonical,
            LabReferenceRangeHigh: row.ReferenceRangeHighCanonical,
            LabReferenceRangeRawText: row.ReferenceRangeRawText,
            LabPrintedAbnormalFlag: row.PrintedAbnormalFlag,
            EvaluatedAbnormalFlag: evaluatedFlag,
            EffectiveReferenceRangeLow: row.ReferenceRangeLowCanonical,
            EffectiveReferenceRangeHigh: row.ReferenceRangeHighCanonical,
            ReferenceRangeSource: rangeSource,
            AgeDaysAtObservation: obsAge.TotalDays,
            ClinicalModeAtObservation: obsAge.Mode,
            ExtractionConfidence: row.CatalogMatch is not null ? 0.98m : 0.85m,
            CreatedAtUtc: createdAtUtc);
    }

    private static LabAbnormalityClassification EvaluateFlag(
        string comparator,
        decimal? value,
        decimal? low,
        decimal? high,
        LabAbnormalityClassification? printed)
    {
        if (!string.Equals(comparator, "=", StringComparison.Ordinal))
        {
            if (comparator.StartsWith('<') && high.HasValue && value.HasValue && value.Value <= high.Value && !low.HasValue)
            {
                return LabAbnormalityClassification.Normal;
            }

            return printed ?? LabAbnormalityClassification.Indeterminate;
        }

        if (value.HasValue)
        {
            if (low.HasValue && value.Value < low.Value)
            {
                return printed is LabAbnormalityClassification.CriticalPanicLow
                    ? LabAbnormalityClassification.CriticalPanicLow
                    : LabAbnormalityClassification.Low;
            }

            if (high.HasValue && value.Value > high.Value)
            {
                return printed is LabAbnormalityClassification.CriticalPanicHigh
                    ? LabAbnormalityClassification.CriticalPanicHigh
                    : LabAbnormalityClassification.High;
            }

            if (low.HasValue || high.HasValue)
            {
                return LabAbnormalityClassification.Normal;
            }
        }

        return printed ?? LabAbnormalityClassification.Normal;
    }
}
