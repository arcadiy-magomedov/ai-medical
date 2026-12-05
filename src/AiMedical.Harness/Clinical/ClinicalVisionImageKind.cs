using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Classifies an uploaded image or scanned page inspected by <c>ClinicalVisionIntake</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ClinicalVisionImageKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<ClinicalVisionImageKind>))]
public enum ClinicalVisionImageKind
{
    /// <summary>
    /// Photograph of a physical finding, skin rash, lesion, facial/bodily region, swelling, wound, or patient-submitted visual symptom check.
    /// </summary>
    [JsonStringEnumMemberName("physical_finding_or_skin")]
    PhysicalFindingOrSkin = 0,

    /// <summary>
    /// Photograph or scan of a clinical document, laboratory table, prescription, imaging report, or medical device readout.
    /// </summary>
    [JsonStringEnumMemberName("clinical_document_or_device")]
    ClinicalDocumentOrDevice = 1,

    /// <summary>
    /// Unreadable, corrupted, or non-clinical image without medical text or visible anatomical content.
    /// </summary>
    [JsonStringEnumMemberName("unreadable_or_non_clinical")]
    UnreadableOrNonClinical = 2,
}
