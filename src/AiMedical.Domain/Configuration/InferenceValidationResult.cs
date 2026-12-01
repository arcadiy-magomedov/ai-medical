namespace AiMedical.Domain.Configuration;

/// <summary>
/// Captures the deterministic validation result and resolved provider routing metadata for <see cref="LlmInferenceOptions"/>.
/// </summary>
/// <param name="IsValid">Indicates whether all ADR-008 and ADR-010 transport, authentication, and model-diversity invariants passed.</param>
/// <param name="Errors">Ordered validation error messages; empty when <paramref name="IsValid"/> is <see langword="true"/>.</param>
/// <param name="PrimaryProviderType">Resolved provider type (<c>openai</c> or <c>azure</c>) for the primary endpoint, or <see langword="null"/> in <see cref="LlmInferenceMode.Copilot"/> mode.</param>
/// <param name="VerifierProviderType">Resolved provider type for the verifier endpoint, or <see langword="null"/> in <see cref="LlmInferenceMode.Copilot"/> mode.</param>
/// <param name="PrimaryUsesLoopbackHttp">Indicates whether the primary endpoint uses opt-in loopback <c>http://</c>.</param>
/// <param name="VerifierUsesLoopbackHttp">Indicates whether the verifier endpoint uses opt-in loopback <c>http://</c>.</param>
public sealed record InferenceValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    string? PrimaryProviderType,
    string? VerifierProviderType,
    bool PrimaryUsesLoopbackHttp,
    bool VerifierUsesLoopbackHttp);
