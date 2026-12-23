using System.ComponentModel;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Configuration;

/// <summary>Reasoning effort requested for a model role.</summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<InferenceReasoningEffort>))]
[JsonConverter(typeof(JsonStringEnumConverter<InferenceReasoningEffort>))]
public enum InferenceReasoningEffort
{
    /// <summary>Default for conversational turns.</summary>
    [JsonStringEnumMemberName("low")]
    Low,

    /// <summary>Default for clinical reviews.</summary>
    [JsonStringEnumMemberName("medium")]
    Medium,

    /// <summary>Additional reasoning for models that support it.</summary>
    [JsonStringEnumMemberName("high")]
    High,
}
