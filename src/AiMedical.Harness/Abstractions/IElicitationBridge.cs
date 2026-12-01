namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Callback bridge allowing <c>AiMedical.Bot.Host</c> (or deterministic offline tests) to satisfy interactive clarification questions during a turn.
/// </summary>
public interface IElicitationBridge
{
    /// <summary>
    /// Requests a localized clarification answer from the user.
    /// </summary>
    /// <param name="prompt">Localized question and optional quick-reply choices.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The user's <see cref="ElicitationResponseDto"/>, or <see langword="null"/> if interactive elicitation is unavailable.</returns>
    Task<ElicitationResponseDto?> RequestClarificationAsync(
        ElicitationPromptDto prompt,
        CancellationToken ct);
}
