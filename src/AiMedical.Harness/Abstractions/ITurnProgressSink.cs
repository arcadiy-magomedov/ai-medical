namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Optional real-time progress and draft-streaming sink invoked by harness orchestrators and
/// <see cref="ICopilotAgentTransport"/> so chat transports can render animated streaming drafts (<c>sendMessageDraft</c>).
/// </summary>
public interface ITurnProgressSink
{
    /// <summary>
    /// Reports a non-PHI human-readable progress stage update (for example, consulting a local specialist or verifying clinical citations).
    /// </summary>
    /// <param name="stageText">Localized, emoji-free stage label.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A value task representing the best-effort draft update.</returns>
    ValueTask ReportStageAsync(string stageText, CancellationToken ct = default);
}
