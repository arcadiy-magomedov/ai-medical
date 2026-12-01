using System.ComponentModel;
using System.Text.Json.Serialization;

namespace AiMedical.Domain.Configuration;

/// <summary>
/// Selects the authentication mechanism configured via <c>AIMED__INFERENCE__AUTH</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<InferenceAuthMode>))]
[JsonConverter(typeof(JsonStringEnumConverter<InferenceAuthMode>))]
public enum InferenceAuthMode
{
    /// <summary>
    /// Keyless Microsoft Entra ID token authentication on scope <c>https://ai.azure.com/.default</c> (<c>entra_id</c>).
    /// </summary>
    [JsonStringEnumMemberName("entra_id")]
    EntraId = 0,

    /// <summary>
    /// Static API key authentication loaded from the host secret store (<c>api_key</c>).
    /// </summary>
    [JsonStringEnumMemberName("api_key")]
    ApiKey = 1,

    /// <summary>
    /// No explicit provider key (<c>none</c>; valid only for <see cref="LlmInferenceMode.Copilot"/> or verified loopback when <c>AllowLoopbackHttp == true</c>).
    /// </summary>
    [JsonStringEnumMemberName("none")]
    None = 2,
}
