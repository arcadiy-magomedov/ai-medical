namespace AiMedical.Domain.Standardization;

/// <summary>
/// Parameters for appending a standardized observation (or superseding revision) into <c>medical.db.observations</c> (<c>SPEC-09</c>).
/// </summary>
/// <param name="ObservationId">Canonical UUIDv7 observation identifier.</param>
/// <param name="Standardized">Output of <see cref="IStandardizationEngine.Standardize"/>.</param>
/// <param name="Kind">Observation kind.</param>
/// <param name="Modality">Capture modality (<c>lab_report</c>, <c>clinical_note_prose</c>, <c>self_reported</c>, <c>manual</c>).</param>
/// <param name="ObservedAtUtc">UTC observation timestamp.</param>
/// <param name="LocalDate">Canonical local date.</param>
/// <param name="AssertionPolarity">Assertion polarity (<c>present</c>, <c>absent_negated</c>, <c>resolved</c>, <c>historical</c>).</param>
/// <param name="ExtractionId">Optional parent extraction UUIDv7.</param>
/// <param name="SourceDocumentId">Optional source document UUIDv7.</param>
/// <param name="SourcePageNumber">Optional 1-based page number.</param>
/// <param name="SourceRowIndex">0-based row index inside source extraction.</param>
/// <param name="PanelHeadingText">Optional section heading.</param>
/// <param name="SpecimenText">Optional verbatim specimen text.</param>
/// <param name="RefRangeText">Optional verbatim reference range text.</param>
/// <param name="PrintedFlagText">Optional verbatim printed flag.</param>
/// <param name="SupersedesObservationId">Optional active observation ID being amended.</param>
public sealed record WriteSeriesObservationRequest(
    Guid ObservationId,
    StandardizedReadingResult Standardized,
    ObservationKind Kind,
    string Modality,
    DateTimeOffset ObservedAtUtc,
    DateOnly LocalDate,
    string AssertionPolarity = "present",
    Guid? ExtractionId = null,
    Guid? SourceDocumentId = null,
    int? SourcePageNumber = null,
    int SourceRowIndex = 0,
    string PanelHeadingText = "",
    string SpecimenText = "",
    string RefRangeText = "",
    string PrintedFlagText = "",
    Guid? SupersedesObservationId = null);
