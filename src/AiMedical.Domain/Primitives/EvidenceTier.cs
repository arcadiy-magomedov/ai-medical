using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Primitives;

/// <summary>
/// Ranks external biomedical and exercise-science knowledge sources in the 4-layer grounding hierarchy.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<EvidenceTier>))]
[JsonConverter(typeof(JsonStringEnumConverter<EvidenceTier>))]
public enum EvidenceTier
{
    /// <summary>
    /// Authoritative clinical practice guidelines (for example, USPSTF, NICE, KDIGO, AAP, ACSM/NSCA position stands).
    /// </summary>
    [JsonStringEnumMemberName("practice_guideline")]
    PracticeGuideline = 0,

    /// <summary>
    /// Peer-reviewed systematic reviews and meta-analyses indexed in PubMed/Cochrane.
    /// </summary>
    [JsonStringEnumMemberName("systematic_review")]
    SystematicReview = 1,

    /// <summary>
    /// Peer-reviewed clinical consensus monographs (for example, NCBI Bookshelf StatPearls chapters).
    /// </summary>
    [JsonStringEnumMemberName("consensus_monograph")]
    ConsensusMonograph = 2,

    /// <summary>
    /// Structured regulatory drug/device labeling and drug-lab interaction sections (for example, DailyMed SPL / OpenFDA).
    /// </summary>
    [JsonStringEnumMemberName("regulatory_label")]
    RegulatoryLabel = 3,

    /// <summary>
    /// Ontology-linked clinical code reference summaries (for example, NLM MedlinePlus Connect / RxNav).
    /// </summary>
    [JsonStringEnumMemberName("clinical_reference")]
    ClinicalReference = 4,
}
