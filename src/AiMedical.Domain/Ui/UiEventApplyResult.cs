namespace AiMedical.Domain.Ui;

/// <summary>
/// Result of recording a contiguous <c>ui_session_events</c> interaction.
/// </summary>
/// <param name="Outcome">Sequence evaluation outcome.</param>
/// <param name="ExpectedSeq">Authoritative next expected sequence number (<c>last_processed_seq + 1</c>).</param>
/// <param name="DurableAckSeq">Authoritative <c>last_processed_seq</c> committed in SQLCipher.</param>
/// <param name="CurrentStateJson">Authoritative current state JSON.</param>
/// <param name="SessionStatus">Authoritative <see cref="UiSessionStatus"/>.</param>
public sealed record UiEventApplyResult(
    UiEventSeqOutcome Outcome,
    int ExpectedSeq,
    int DurableAckSeq,
    string CurrentStateJson,
    UiSessionStatus SessionStatus)
{
    /// <summary>
    /// Gets the HTTP-equivalent status code (<c>200</c> for applied/retry, <c>409</c> for gap/conflict, <c>403</c> for inactive).
    /// </summary>
    public int StatusCode => Outcome switch
    {
        UiEventSeqOutcome.Applied or UiEventSeqOutcome.DuplicateRetry => 200,
        UiEventSeqOutcome.GapDetected or UiEventSeqOutcome.ConflictNeedsResync => 409,
        _ => 403,
    };
}
