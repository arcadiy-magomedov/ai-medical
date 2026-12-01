namespace AiMedical.Harness.Security;

/// <summary>
/// Immutable result produced by <see cref="LlmPromptPiiScrubber"/> after stripping civil and contact PII from prompt text.
/// </summary>
/// <param name="ScrubbedText">Deterministic pseudonymized text safe for <c>CopilotSession</c> inference.</param>
/// <param name="RedactionCount">Total count of PII spans replaced across the input text.</param>
/// <param name="TriggeredKinds">Distinct <see cref="PiiRedactionKind"/> categories detected and replaced.</param>
public sealed record PiiScrubResult(
    string ScrubbedText,
    int RedactionCount,
    IReadOnlyList<PiiRedactionKind> TriggeredKinds)
{
    /// <summary>
    /// Gets a value indicating whether at least one PII token was scrubbed from the original text.
    /// </summary>
    public bool WasModified => RedactionCount > 0;
}
