using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Classifies the clinical category of an ingested document in <c>medical.db.clinical_documents</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ClinicalDocumentKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<ClinicalDocumentKind>))]
public enum ClinicalDocumentKind
{
    /// <summary>
    /// Laboratory report containing biomarker results.
    /// </summary>
    [JsonStringEnumMemberName("lab_report")]
    LabReport = 0,

    /// <summary>
    /// Radiology or diagnostic imaging report.
    /// </summary>
    [JsonStringEnumMemberName("imaging_report")]
    ImagingReport = 1,

    /// <summary>
    /// Hospital or emergency discharge summary.
    /// </summary>
    [JsonStringEnumMemberName("discharge_summary")]
    DischargeSummary = 2,

    /// <summary>
    /// Outpatient specialist consultation note.
    /// </summary>
    [JsonStringEnumMemberName("specialist_consult")]
    SpecialistConsult = 3,

    /// <summary>
    /// Medication prescription or dispensation record.
    /// </summary>
    [JsonStringEnumMemberName("prescription_record")]
    PrescriptionRecord = 4,

    /// <summary>
    /// Immunization record.
    /// </summary>
    [JsonStringEnumMemberName("vaccination_record")]
    VaccinationRecord = 5,

    /// <summary>
    /// Other clinical documentation.
    /// </summary>
    [JsonStringEnumMemberName("other")]
    Other = 6,
}
