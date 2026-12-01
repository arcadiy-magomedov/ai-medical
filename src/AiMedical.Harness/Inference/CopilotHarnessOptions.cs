using AiMedical.Domain.Configuration;

namespace AiMedical.Harness.Inference;

/// <summary>
/// Runtime isolation, timeout, and multi-provider inference settings for <c>AiMedical.Harness</c> (<c>specs/03</c> Section 1.1 &amp; Section 5).
/// </summary>
public sealed record CopilotHarnessOptions
{
    /// <summary>
    /// Gets the empty filesystem jail directory bound as the working directory for <c>CopilotClientMode.Empty</c>.
    /// </summary>
    public required string EmptyJailDirectory { get; init; }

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
    /// Gets the per-specialist turn timeout.
    /// </summary>
    public TimeSpan SpecialistTimeout { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Gets the maximum number of bounded revision passes when an <c>OnAgentStop</c> safety gate blocks a candidate response.
    /// </summary>
    public int MaxVerifierRevisionRounds { get; init; } = 1;

    /// <summary>
    /// Gets the maximum number of custom tool invocations permitted within a single specialist turn.
    /// </summary>
    public int MaxToolCallsPerTurn { get; init; } = 16;
}
