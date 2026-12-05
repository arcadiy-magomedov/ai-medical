namespace AiMedical.Domain.Ui;

/// <summary>
/// Outcome of an atomic single-winner intake session Compare-and-Swap (<c>SPEC-13</c> Section 5.2, <c>F6</c>).
/// </summary>
public enum IntakeCasOutcome
{
    /// <summary>
    /// Caller won the atomic transition from <c>awaiting_submission</c> to the target terminal state.
    /// </summary>
    Won = 0,

    /// <summary>
    /// Session was already resolved by a concurrent channel (Mini App, chat fallback, Stop, or expiry).
    /// </summary>
    AlreadyResolved = 1,

    /// <summary>
    /// Session row does not exist for <c>(patient_id, ui_session_id)</c>.
    /// </summary>
    NotFound = 2,
}
