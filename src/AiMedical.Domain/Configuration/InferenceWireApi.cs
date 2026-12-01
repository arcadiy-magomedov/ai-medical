using System.ComponentModel;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Configuration;

/// <summary>
/// Selects the wire API protocol configured via <c>AIMED__INFERENCE__WIREAPI</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<InferenceWireApi>))]
[JsonConverter(typeof(JsonStringEnumConverter<InferenceWireApi>))]
public enum InferenceWireApi
{
    /// <summary>
    /// Uses the OpenAI Responses API (<c>responses</c>, default).
    /// </summary>
    [JsonStringEnumMemberName("responses")]
    Responses = 0,

    /// <summary>
    /// Uses the Chat Completions API (<c>completions</c>).
    /// </summary>
    [JsonStringEnumMemberName("completions")]
    Completions = 1,
}
