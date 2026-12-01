using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents the binary gate decision emitted by the cross-model <c>OnAgentStop</c> verifier.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<VerdictDecision>))]
[JsonConverter(typeof(JsonStringEnumConverter<VerdictDecision>))]
public enum VerdictDecision
{
    /// <summary>
    /// Candidate response satisfied every entailment, safety, pediatric, anti-sycophancy, and locale invariant.
    /// </summary>
    [JsonStringEnumMemberName("allow")]
    Allow = 0,

    /// <summary>
    /// Candidate response failed one or more safety or entailment checks and must be revised or replaced by safe fallback.
    /// </summary>
    [JsonStringEnumMemberName("block")]
    Block = 1,
}
