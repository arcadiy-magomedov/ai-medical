namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Transport abstraction over <c>Microsoft.Copilot.SDK</c> v2 sessions enabling real <c>CopilotClient</c> execution in
/// <c>AiMedical.Bot.Host</c> and deterministic multi-specialist + adversarial verifier testing in <c>AiMedical.UnitTests</c>.
/// </summary>
public interface ICopilotAgentTransport : IAsyncDisposable
{
    /// <summary>
    /// Executes a single role-isolated, schema-bound agent turn and deserializes the structured response of type <typeparamref name="TResponse"/>.
    /// </summary>
    /// <typeparam name="TResponse">Target structured DTO contract.</typeparam>
    /// <param name="request">Scrubbed turn configuration, system instructions, closure-pinned tools, and model slot.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The deserialized structured <typeparamref name="TResponse"/>.</returns>
    Task<TResponse> ExecuteStructuredTurnAsync<TResponse>(
        AgentTurnRequest request,
        CancellationToken ct)
        where TResponse : class;
}
