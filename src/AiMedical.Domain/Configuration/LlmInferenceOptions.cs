using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Domain.Configuration;

/// <summary>
/// Typed configuration options bound to <c>AIMED__INFERENCE__*</c> governing primary and cross-model verifier LLM backends.
/// </summary>
public sealed record LlmInferenceOptions
{
    private const string RedactedPlaceholder = "[REDACTED]";

    /// <summary>
    /// Gets the active LLM inference backend mode (<c>AIMED__INFERENCE__MODE</c>).
    /// </summary>
    public LlmInferenceMode Mode { get; init; } = LlmInferenceMode.Copilot;

    /// <summary>
    /// Gets the primary inference endpoint URL (<c>AIMED__INFERENCE__BASEURL</c>); required when <see cref="Mode"/> is not <see cref="LlmInferenceMode.Copilot"/>.
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Bound directly from AIMED__INFERENCE__BASEURL configuration strings and validated deterministically by InferenceOptionsValidator.")]
    [SuppressMessage("Major Code Smell", "S3996:URI properties should not be strings", Justification = "Bound directly from AIMED__INFERENCE__BASEURL configuration strings and validated deterministically by InferenceOptionsValidator.")]
    public string? BaseUrl { get; init; }

    /// <summary>
    /// Gets the primary clinical and trainer specialist model or deployment identifier (<c>AIMED__INFERENCE__MODEL</c>).
    /// </summary>
    public string Model { get; init; } = "gpt-5.3-codex";

    /// <summary>Optional low-latency model or deployment for dialogue. Defaults to <see cref="Model"/>.</summary>
    public string? DialogueModel { get; init; }

    /// <summary>Reasoning effort for short conversational turns and record retrieval.</summary>
    public InferenceReasoningEffort DialogueReasoningEffort { get; init; } = InferenceReasoningEffort.Low;

    /// <summary>Reasoning effort for clinical analysis, including private background reviews.</summary>
    public InferenceReasoningEffort ClinicalReasoningEffort { get; init; } = InferenceReasoningEffort.Medium;

    /// <summary>
    /// Gets the optional vision/multimodal extraction model override; defaults to <see cref="Model"/> when <see langword="null"/>.
    /// </summary>
    public string? ExtractionVisionModel { get; init; }

    /// <summary>
    /// Gets the optional dedicated endpoint URL override for the cross-model <c>OnAgentStop</c> verifier; defaults to <see cref="BaseUrl"/> when <see langword="null"/>.
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Bound directly from AIMED__INFERENCE__VERIFIERBASEURL configuration strings and validated deterministically by InferenceOptionsValidator.")]
    [SuppressMessage("Major Code Smell", "S3996:URI properties should not be strings", Justification = "Bound directly from AIMED__INFERENCE__VERIFIERBASEURL configuration strings and validated deterministically by InferenceOptionsValidator.")]
    public string? VerifierBaseUrl { get; init; }

    /// <summary>
    /// Gets the independent cross-model <c>OnAgentStop</c> entailment and safety verifier model identifier (<c>AIMED__INFERENCE__VERIFIERMODEL</c>).
    /// </summary>
    public string VerifierModel { get; init; } = "gpt-5.6-luna";

    /// <summary>
    /// Gets the optional explicit provider type override for the verifier connection (for example, <c>openai</c>, <c>azure</c>, or <c>anthropic</c>).
    /// </summary>
    public string? VerifierProviderType { get; init; }

    /// <summary>
    /// Gets the wire protocol used for OpenAI-compatible and Azure Foundry v1 endpoints (<c>AIMED__INFERENCE__WIREAPI</c>).
    /// </summary>
    public InferenceWireApi WireApi { get; init; } = InferenceWireApi.Responses;

    /// <summary>
    /// Gets the optional wire protocol override for the verifier connection.
    /// </summary>
    public InferenceWireApi? VerifierWireApi { get; init; }

    /// <summary>
    /// Gets the authentication mode for outbound inference calls (<c>AIMED__INFERENCE__AUTH</c>).
    /// </summary>
    public InferenceAuthMode Auth { get; init; } = InferenceAuthMode.None;

    /// <summary>
    /// Gets the optional authentication mode override for the verifier connection.
    /// </summary>
    public InferenceAuthMode? VerifierAuth { get; init; }

    /// <summary>
    /// Gets the primary API key secret when <see cref="Auth"/> is <see cref="InferenceAuthMode.ApiKey"/> (<c>AIMED__INFERENCE__APIKEY</c>; always redacted in <see cref="ToString"/>).
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// Gets the optional API key override for the verifier connection when <see cref="VerifierAuth"/> is <see cref="InferenceAuthMode.ApiKey"/> (always redacted in <see cref="ToString"/>).
    /// </summary>
    public string? VerifierApiKey { get; init; }

    /// <summary>
    /// Gets the optional Azure REST API version applied when <see cref="Mode"/> is <see cref="LlmInferenceMode.AzureFoundry"/> on a native <c>azure</c> route (<c>AIMED__INFERENCE__AZUREAPIVERSION</c>).
    /// </summary>
    public string? AzureApiVersion { get; init; }

    /// <summary>
    /// Gets a value indicating whether plaintext <c>http://</c> is permitted strictly for verified loopback hosts (<c>127.0.0.1</c>, <c>::1</c>, <c>localhost</c>). Defaults to <see langword="false"/>.
    /// </summary>
    public bool AllowLoopbackHttp { get; init; }

    /// <summary>
    /// Returns a diagnostic string representation with <see cref="ApiKey"/> and <see cref="VerifierApiKey"/> strictly redacted.
    /// </summary>
    /// <returns>A secret-safe string representation of <see cref="LlmInferenceOptions"/>.</returns>
    public override string ToString()
    {
        string apiKeyDisplay = string.IsNullOrEmpty(ApiKey) ? "null" : RedactedPlaceholder;
        string verifierApiKeyDisplay = string.IsNullOrEmpty(VerifierApiKey) ? "null" : RedactedPlaceholder;

        return $"LlmInferenceOptions {{ Mode = {Mode}, BaseUrl = {BaseUrl ?? "null"}, Model = {Model}, VerifierBaseUrl = {VerifierBaseUrl ?? "null"}, VerifierModel = {VerifierModel}, WireApi = {WireApi}, Auth = {Auth}, ApiKey = {apiKeyDisplay}, VerifierApiKey = {verifierApiKeyDisplay}, AzureApiVersion = {AzureApiVersion ?? "null"}, AllowLoopbackHttp = {AllowLoopbackHttp} }}";
    }
}
