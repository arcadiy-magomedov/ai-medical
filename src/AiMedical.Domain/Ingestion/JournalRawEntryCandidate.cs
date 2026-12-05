namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Closed-schema candidate emitted by the sentence-splitting model before deterministic C# validation (<c>SPEC-10</c> Section 4).
/// </summary>
/// <param name="Quote">Exact span copied character for character from the user's message.</param>
/// <param name="Kind"><c>measurement</c>, <c>symptom</c>, <c>condition</c>, <c>medication</c>, or <c>other</c>.</param>
/// <param name="Name">Name in the user's own words and language.</param>
/// <param name="Value">Numeric value as written (measurements only).</param>
/// <param name="Unit">Unit as written (measurements only).</param>
/// <param name="Assertion"><c>present</c>, <c>negated</c>, <c>hypothetical</c>, or <c>stopped</c>.</param>
/// <param name="Subject"><c>self</c> or <c>other</c>.</param>
/// <param name="DoseText">Medication dose as written.</param>
/// <param name="ScheduleText">Medication frequency as written.</param>
public sealed record JournalRawEntryCandidate(
    string Quote,
    string Kind,
    string Name,
    string Value = "",
    string Unit = "",
    string Assertion = "present",
    string Subject = "self",
    string DoseText = "",
    string ScheduleText = "");
