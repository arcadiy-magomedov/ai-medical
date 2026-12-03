using AiMedical.Domain.Configuration;

namespace AiMedical.Harness.Inference;

/// <summary>
/// Runtime isolation, timeout, and multi-provider inference settings for <c>AiMedical.Harness</c> (<c>specs/03</c> Section 1.1 &amp; Section 5).
/// </summary>
public sealed record CopilotHarnessOptions
{
    private const string RedactedPlaceholder = "[REDACTED]";

    /// <summary>
    /// Gets the empty filesystem jail directory bound as the working directory for <c>CopilotClientMode.Empty</c>.
    /// </summary>
    public required string EmptyJailDirectory { get; init; }

    /// <summary>
    /// Gets the optional writable (<c>0700</c> on Unix) runtime state directory passed as <c>baseDirectory</c> for <c>copilot-runtime</c>;
    /// defaults to a sibling <c>copilot-state</c> directory beside <see cref="EmptyJailDirectory"/> when <see langword="null"/> (ADR-012).
    /// </summary>
    public string? RuntimeStateDirectory { get; init; }

    /// <summary>
    /// Gets the optional GitHub token (<c>COPILOT_GITHUB_TOKEN</c> / <c>GH_TOKEN</c> / <c>GITHUB_TOKEN</c>) used when
    /// <see cref="LlmInferenceOptions.Mode"/> is <see cref="LlmInferenceMode.Copilot"/> (always redacted in <see cref="ToString"/>).
    /// </summary>
    public string? GitHubToken { get; init; }

    /// <summary>
    /// Gets the local IPC transport mode (<see cref="CopilotTransportKind.Stdio"/> by default).
    /// </summary>
    public CopilotTransportKind Transport { get; init; } = CopilotTransportKind.Stdio;

    /// <summary>
    /// Gets the validated <see cref="LlmInferenceOptions"/> governing primary and cross-model verifier backends.
    /// </summary>
    public required LlmInferenceOptions Inference { get; init; }

    /// <summary>
    /// Gets the idle eviction TTL for cached conversational sessions.
    /// </summary>
    public TimeSpan SessionIdleTtl { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Gets the per-specialist turn timeout (120 seconds by default per ADR-012).
    /// </summary>
    public TimeSpan SpecialistTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Gets the maximum number of bounded revision passes when an <c>OnAgentStop</c> safety gate blocks a candidate response.
    /// </summary>
    public int MaxVerifierRevisionRounds { get; init; } = 1;

    /// <summary>
    /// Gets the maximum number of custom tool invocations permitted within a single specialist turn.
    /// </summary>
    public int MaxToolCallsPerTurn { get; init; } = 16;

    /// <summary>
    /// Returns a diagnostic string representation with <see cref="GitHubToken"/> strictly redacted.
    /// </summary>
    /// <returns>A secret-safe string representation of <see cref="CopilotHarnessOptions"/>.</returns>
    public override string ToString()
    {
        string tokenDisplay = string.IsNullOrEmpty(GitHubToken) ? "null" : RedactedPlaceholder;
        return $"CopilotHarnessOptions {{ EmptyJailDirectory = {EmptyJailDirectory}, RuntimeStateDirectory = {RuntimeStateDirectory ?? "null"}, GitHubToken = {tokenDisplay}, Transport = {Transport}, Inference = {Inference}, SessionIdleTtl = {SessionIdleTtl}, SpecialistTimeout = {SpecialistTimeout}, MaxVerifierRevisionRounds = {MaxVerifierRevisionRounds}, MaxToolCallsPerTurn = {MaxToolCallsPerTurn} }}";
    }
}
