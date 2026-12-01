using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Classifies the natural-language inference (NLI) entailment status of a single claim against cited records and <see cref="EvidenceChunk"/> excerpts.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<EntailmentOutcome>))]
[JsonConverter(typeof(JsonStringEnumConverter<EntailmentOutcome>))]
public enum EntailmentOutcome
{
    /// <summary>
    /// Claim is fully entailed by cited patient records, deterministic calculations, and verbatim evidence chunks.
    /// </summary>
    [JsonStringEnumMemberName("entailed")]
    Entailed = 0,

    /// <summary>
    /// Claim introduces assertions not supported by the cited evidence or patient records.
    /// </summary>
    [JsonStringEnumMemberName("neutral_ungrounded")]
    NeutralUngrounded = 1,

    /// <summary>
    /// Claim contradicts cited evidence, deterministic calculation outputs, or recorded values.
    /// </summary>
    [JsonStringEnumMemberName("contradicted")]
    Contradicted = 2,

    /// <summary>
    /// Claim inverts physiological directionality, units, or adult-vs-pediatric norms.
    /// </summary>
    [JsonStringEnumMemberName("physiologically_inverted")]
    PhysiologicallyInverted = 3,
}
