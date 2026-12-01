namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Localized interactive clarification prompt dispatched via <see cref="IElicitationBridge"/> when critical clinical or training context is missing.
/// </summary>
/// <param name="QuestionLocalized">User-facing clarifying question authored in <paramref name="TargetLocale"/>.</param>
/// <param name="SuggestedChoices">Optional localized quick-reply options.</param>
/// <param name="AllowFreeform">Indicates whether free-text answers are accepted alongside suggested choices.</param>
/// <param name="TargetLocale">Normalized target user locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
public sealed record ElicitationPromptDto(
    string QuestionLocalized,
    IReadOnlyList<string> SuggestedChoices,
    bool AllowFreeform,
    string TargetLocale);
