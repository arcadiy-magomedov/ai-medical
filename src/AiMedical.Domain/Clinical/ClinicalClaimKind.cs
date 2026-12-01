using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Classifies the epistemic and citation requirements of an individual <see cref="ClinicalClaimDto"/>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ClinicalClaimKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<ClinicalClaimKind>))]
public enum ClinicalClaimKind
{
    /// <summary>
    /// Direct restatement of a patient's recorded biomarker, vital sign, or calculated metric (requires patient record or calculation provenance IDs).
    /// </summary>
    [JsonStringEnumMemberName("patient_observation")]
    PatientObservation = 0,

    /// <summary>
    /// Physiological or clinical interpretation linking patient data to biomedical evidence.
    /// </summary>
    [JsonStringEnumMemberName("clinical_interpretation")]
    ClinicalInterpretation = 1,

    /// <summary>
    /// Practice-guideline or systematic-review consensus statement (requires <see cref="EvidenceChunk"/> citations).
    /// </summary>
    [JsonStringEnumMemberName("guideline_recommendation")]
    GuidelineRecommendation = 2,

    /// <summary>
    /// Pre-analytical assay interference (for example, biotin immunoassay distortion) or medication safety warning.
    /// </summary>
    [JsonStringEnumMemberName("interference_or_safety")]
    InterferenceOrSafety = 3,

    /// <summary>
    /// Age-stratified pediatric physiology, reference-interval, or dosing-bound note (<c>Age &lt; 18</c>).
    /// </summary>
    [JsonStringEnumMemberName("pediatric_note")]
    PediatricNote = 4,
}
