namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Transport-agnostic payload for Telegram's <c>stopped_message_generation</c> (<c>MessageGenerationStopped</c>) update
/// delivered when a user taps the Stop button on an active streaming draft.
/// </summary>
/// <param name="ChatId">Target private Telegram chat ID.</param>
/// <param name="MessageThreadId">Normalized thread ID (<c>0</c> for root chat; <c>&gt; 0</c> for Forum Topics).</param>
/// <param name="DraftId">Identifier of the streaming draft stopped by the user.</param>
internal sealed record StoppedGenerationUpdatePayload(
    long ChatId,
    int MessageThreadId,
    long DraftId);
