namespace AiMedical.Domain.Jobs;

/// <summary>
/// Lifecycle state of a lease-fenced durable job in <c>medical.db.background_jobs</c> (<c>SPEC-11</c> H5, H14, H15).
/// </summary>
public enum BackgroundJobStatus
{
    /// <summary>
    /// Accepted and awaiting claim by a worker.
    /// </summary>
    Queued = 0,

    /// <summary>
    /// Currently claimed under an active lease generation.
    /// </summary>
    Running = 1,

    /// <summary>
    /// Paused awaiting mid-turn user clarification before its expiration deadline.
    /// </summary>
    AwaitingUserInput = 2,

    /// <summary>
    /// Verified response payload committed to outbox and awaiting outbound Telegram delivery.
    /// </summary>
    ReadyToDeliver = 3,

    /// <summary>
    /// Verified response delivered to Telegram and finalized.
    /// </summary>
    Completed = 4,

    /// <summary>
    /// Cancelled by an explicit user <c>Stop</c> or <c>/cancel</c> action.
    /// </summary>
    CancelledByUser = 5,

    /// <summary>
    /// Aborted because account, binding, or route authorization was revoked.
    /// </summary>
    CancelledAuthRevoked = 6,

    /// <summary>
    /// Terminated after exhausting bounded retry attempts.
    /// </summary>
    Failed = 7,
}
