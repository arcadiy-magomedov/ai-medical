namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Deterministic pre-write validation outcome for a free-text health journal entry (<c>SPEC-10</c> Section 4).
/// </summary>
/// <param name="IsAccepted">Whether the entry passed quote, subject, and hypothetical gates.</param>
/// <param name="SkipReasonCode">Machine-readable skip token when rejected (<c>not_in_sentence</c>, <c>someone_else</c>, <c>hypothetical</c>, <c>no_value</c>, <c>unclear</c>).</param>
/// <param name="Kind">Validated entry kind.</param>
/// <param name="VerbatimQuote">Verified verbatim substring.</param>
/// <param name="NameText">Entry name.</param>
/// <param name="ValueText">Entry value.</param>
/// <param name="UnitText">Entry unit.</param>
/// <param name="AssertionPolarity"><c>present</c> or <c>absent_negated</c> (negation-locked).</param>
/// <param name="DoseText">Medication dose string.</param>
/// <param name="ScheduleText">Medication schedule string.</param>
/// <param name="ClosesActiveMedication">True when <c>assertion == stopped</c> on a medication.</param>
public sealed record ValidatedJournalEntry(
    bool IsAccepted,
    string SkipReasonCode,
    JournalEntryKind Kind,
    string VerbatimQuote,
    string NameText,
    string ValueText,
    string UnitText,
    string AssertionPolarity,
    string DoseText = "",
    string ScheduleText = "",
    bool ClosesActiveMedication = false);
