using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Identifies the structured section of a <see cref="GroundedClinicalAdviceDto"/> response to which a <see cref="ClinicalClaimDto"/> belongs.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ClinicalAdviceSection>))]
[JsonConverter(typeof(JsonStringEnumConverter<ClinicalAdviceSection>))]
public enum ClinicalAdviceSection
{
    /// <summary>
    /// High-level clinical takeaway summary.
    /// </summary>
    [JsonStringEnumMemberName("summary")]
    Summary = 0,

    /// <summary>
    /// Biomarker and longitudinal laboratory interpretation.
    /// </summary>
    [JsonStringEnumMemberName("labs")]
    Labs = 1,

    /// <summary>
    /// Informational differential considerations to discuss with a clinician.
    /// </summary>
    [JsonStringEnumMemberName("differentials")]
    Differentials = 2,

    /// <summary>
    /// Medication, supplement, dosing-bound, and pre-analytical assay interference notes.
    /// </summary>
    [JsonStringEnumMemberName("pharmacology")]
    Pharmacology = 3,

    /// <summary>
    /// Suggested follow-up questions for the patient's licensed physician.
    /// </summary>
    [JsonStringEnumMemberName("clinician_questions")]
    ClinicianQuestions = 4,

    /// <summary>
    /// Safe informational next steps and monitoring guidance.
    /// </summary>
    [JsonStringEnumMemberName("action_plan")]
    ActionPlan = 5,
}
