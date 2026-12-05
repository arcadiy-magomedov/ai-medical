using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Immutable, PII-scrubbed turn execution request dispatched through <see cref="ICopilotAgentTransport"/>.
/// </summary>
/// <param name="Role">Role-separated specialist or verifier role.</param>
/// <param name="ModelSlot">Target inference model slot (<see cref="AgentModelSlot.PrimaryReasoning"/> vs <see cref="AgentModelSlot.VerifierEntailment"/>).</param>
/// <param name="SystemInstructions">Role-specific system prompt instructions.</param>
/// <param name="ScrubbedUserPrompt">Civil-PII-scrubbed prompt payload (<c>LlmPromptPiiScrubber</c>).</param>
/// <param name="AllowedTools">Explicit allowlist of closure-pinned <see cref="AIFunction"/> tools (<c>[]</c> for stateless verifiers).</param>
/// <param name="TargetLocale">Normalized target user locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
/// <param name="SessionId">Optional logical session identifier.</param>
/// <param name="ElicitationBridge">Optional interactive user clarification bridge.</param>
/// <param name="Timeout">Optional per-turn execution timeout.</param>
/// <param name="KnownPatientNames">Optional patient display/legal names and aliases scrubbed from interactive elicitation answers.</param>
/// <param name="ProgressSink">Optional real-time progress sink for streaming status drafts.</param>
/// <param name="ImageAttachments">Optional metadata-stripped in-memory images for multimodal vision reasoning.</param>
public sealed record AgentTurnRequest(
    AgentRoleKind Role,
    AgentModelSlot ModelSlot,
    string SystemInstructions,
    string ScrubbedUserPrompt,
    IReadOnlyList<AIFunction> AllowedTools,
    string TargetLocale,
    string? SessionId = null,
    IElicitationBridge? ElicitationBridge = null,
    TimeSpan? Timeout = null,
    IReadOnlyCollection<string>? KnownPatientNames = null,
    ITurnProgressSink? ProgressSink = null,
    IReadOnlyList<AgentImageAttachment>? ImageAttachments = null);
