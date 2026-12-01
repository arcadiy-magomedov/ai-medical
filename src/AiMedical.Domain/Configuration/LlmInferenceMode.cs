using System.ComponentModel;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Configuration;

/// <summary>
/// Selects the LLM inference backend mode configured via <c>AIMED__INFERENCE__MODE</c> (ADR-008 &amp; ADR-010).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<LlmInferenceMode>))]
[JsonConverter(typeof(JsonStringEnumConverter<LlmInferenceMode>))]
public enum LlmInferenceMode
{
    /// <summary>
    /// Uses the authenticated GitHub Copilot CAPI subscription (<c>copilot</c>, default).
    /// </summary>
    [JsonStringEnumMemberName("copilot")]
    Copilot = 0,

    /// <summary>
    /// Connects to an OpenAI-compatible inference endpoint such as OpenAI, LiteLLM, vLLM, Ollama, or Foundry Local (<c>openai_compatible</c>).
    /// </summary>
    [JsonStringEnumMemberName("openai_compatible")]
    OpenAiCompatible = 1,

    /// <summary>
    /// Connects to an Azure AI Foundry or Azure OpenAI deployment (<c>azure_foundry</c>).
    /// </summary>
    [JsonStringEnumMemberName("azure_foundry")]
    AzureFoundry = 2,
}
