namespace AiMedical.Domain.Ui;

/// <summary>
/// Classification of contiguous client sequence evaluation (<c>SPEC-13</c> Section 7.2, <c>F9</c>).
/// </summary>
public enum UiEventSeqOutcome
{
    /// <summary>
    /// Accepted <c>seq == last_processed_seq + 1</c> and durably advanced session state.
    /// </summary>
    Applied = 0,

    /// <summary>
    /// Idempotent network retry (<c>seq &lt;= last_processed_seq</c> with matching SHA-256 payload digest).
    /// </summary>
    DuplicateRetry = 1,

    /// <summary>
    /// Rejected out-of-order gap (<c>seq &gt; last_processed_seq + 1</c>); <c>last_processed_seq</c> unchanged (<c>HTTP 409</c>).
    /// </summary>
    GapDetected = 2,

    /// <summary>
    /// Rejected split-tab conflict (<c>seq &lt;= last_processed_seq</c> with differing SHA-256 digest; <c>HTTP 409</c>).
    /// </summary>
    ConflictNeedsResync = 3,

    /// <summary>
    /// Session is closed, revoked, or expired.
    /// </summary>
    SessionInactive = 4,
}
