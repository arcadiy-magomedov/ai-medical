namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Free-text health journal entry category (<c>SPEC-10</c> Section 4).
/// </summary>
public enum JournalEntryKind
{
    /// <summary>
    /// Numeric measurement (e.g., BP 148/94, temp 38.5).
    /// </summary>
    Measurement = 0,

    /// <summary>
    /// Subjective symptom (e.g., headache, cough).
    /// </summary>
    Symptom = 1,

    /// <summary>
    /// Named diagnosis/condition.
    /// </summary>
    Condition = 2,

    /// <summary>
    /// Medication taken, started, or stopped.
    /// </summary>
    Medication = 3,

    /// <summary>
    /// Lifestyle/diary note.
    /// </summary>
    Other = 4,
}
