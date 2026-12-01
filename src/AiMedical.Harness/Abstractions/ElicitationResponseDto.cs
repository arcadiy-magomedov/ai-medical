namespace AiMedical.Harness.Abstractions;

/// <summary>
/// User response returned by <see cref="IElicitationBridge"/> for an interactive clarification request.
/// </summary>
/// <param name="Answered">True when the user supplied an answer.</param>
/// <param name="AnswerText">Raw user answer text (must be passed through <c>LlmPromptPiiScrubber</c> before prompt injection).</param>
/// <param name="DeclinedOrCancelled">True when the user explicitly skipped or cancelled the question.</param>
public sealed record ElicitationResponseDto(
    bool Answered,
    string? AnswerText,
    bool DeclinedOrCancelled = false)
{
    /// <summary>
    /// Gets or initializes optional structured form field values returned by an elicitation bridge; all string values are scrubbed before SDK return.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? StructuredFields { get; init; }
}
