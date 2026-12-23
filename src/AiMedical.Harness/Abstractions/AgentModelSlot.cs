namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Logical inference model slot resolved by <c>SessionInferenceOptionsFactory</c> across <c>copilot</c>, <c>openai_compatible</c>, and <c>azure_foundry</c>.
/// </summary>
public enum AgentModelSlot
{
    /// <summary>
    /// Primary specialist reasoning slot (<c>primary/reasoning</c> or <c>LlmInferenceOptions.Model</c>).
    /// </summary>
    PrimaryReasoning = 0,

    /// <summary>
    /// Multimodal/vision document extraction slot (<c>primary/vision</c> or <c>LlmInferenceOptions.ExtractionVisionModel ?? Model</c>).
    /// </summary>
    PrimaryVision = 1,

    /// <summary>
    /// Independent cross-model <c>OnAgentStop</c> safety and entailment verifier slot (<c>verifier/entailment</c> or <c>LlmInferenceOptions.VerifierModel</c>).
    /// </summary>
    VerifierEntailment = 2,

    /// <summary>Low-latency patient dialogue using the primary provider and optional dialogue model override.</summary>
    PrimaryDialogue = 3,
}
