namespace AiMedical.Domain.Jobs;

/// <summary>
/// Persistence port for lease-fenced durable jobs, idempotent side-effect receipts, and transactional delivery outboxes
/// inside per-user SQLCipher <c>medical.db</c> vaults (<c>SPEC-11</c> Part C).
/// </summary>
public interface IBackgroundJobRepository
{
    /// <summary>
    /// Idempotently inserts a durable job keyed by <c>(TelegramChatId, SourceUpdateId)</c>, returning the existing row on replay.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="request">Job creation parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The newly inserted or pre-existing <see cref="BackgroundJobRecord"/>.</returns>
    Task<BackgroundJobRecord> EnqueueOrGetJobAsync(
        Guid userId,
        EnqueueBackgroundJobRequest request,
        CancellationToken ct);

    /// <summary>
    /// Coalesces a background <see cref="BackgroundJobKind.StewardRebuild"/> job for <paramref name="patientId"/> so rapid uploads trigger one pass.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Target patient UUIDv7 identifier.</param>
    /// <param name="telegramChatId">Originating chat ID (<c>0</c> when offline).</param>
    /// <param name="allowlistRevision">Current allowlist revision.</param>
    /// <param name="nowUtc">Current UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The queued or coalesced <see cref="BackgroundJobRecord"/>.</returns>
    Task<BackgroundJobRecord> EnqueueCoalescedStewardRebuildAsync(
        Guid userId,
        Guid patientId,
        long telegramChatId,
        long allowlistRevision,
        DateTimeOffset nowUtc,
        CancellationToken ct);

    /// <summary>
    /// Retrieves a job by its canonical UUIDv7 identifier.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="jobId">Target job UUIDv7 identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="BackgroundJobRecord"/>, or <see langword="null"/>.</returns>
    Task<BackgroundJobRecord?> GetJobByIdAsync(
        Guid userId,
        Guid jobId,
        CancellationToken ct);

    /// <summary>Reads the last successfully delivered clinical outbox preceding a job in the same patient and chat compartment.</summary>
    /// <param name="userId">Owning vault.</param>
    /// <param name="jobId">Accepted clinical job that bounds the history, including on replay.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Previous verified outbox JSON, or null for a new conversation.</returns>
    Task<string?> GetPrecedingClinicalOutboxAsync(Guid userId, Guid jobId, CancellationToken ct);

    /// <summary>
    /// Atomically claims a specific runnable job (queued, ready-to-deliver, or expired-lease running) and increments <c>LeaseGeneration</c>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="jobId">Target job UUIDv7 identifier.</param>
    /// <param name="workerOwnerId">Claiming worker identifier.</param>
    /// <param name="leaseDuration">Lease duration before expiration recovery is allowed.</param>
    /// <param name="nowUtc">Current UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The claimed <see cref="BackgroundJobRecord"/> with updated <c>LeaseGeneration</c>, or <see langword="null"/> if not claimable.</returns>
    Task<BackgroundJobRecord?> TryClaimJobAsync(
        Guid userId,
        Guid jobId,
        string workerOwnerId,
        TimeSpan leaseDuration,
        DateTimeOffset nowUtc,
        CancellationToken ct);

    /// <summary>
    /// Lists claimable jobs (queued, ready-to-deliver, or expired-lease running/awaiting) in FIFO order for a user vault.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="nowUtc">Current UTC timestamp.</param>
    /// <param name="maxResults">Maximum rows to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered list of runnable <see cref="BackgroundJobRecord"/> items.</returns>
    Task<IReadOnlyList<BackgroundJobRecord>> ListClaimableJobsAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        int maxResults,
        CancellationToken ct);

    /// <summary>
    /// Atomically advances a job's stage checkpoint and optionally records an idempotent side-effect receipt under lease-generation fencing.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="jobId">Target job UUIDv7 identifier.</param>
    /// <param name="expectedLeaseGeneration">Expected fencing token.</param>
    /// <param name="nextStage">Updated stage key.</param>
    /// <param name="checkpointJson">Updated checkpoint JSON.</param>
    /// <param name="effectReceipt">Optional side-effect receipt to commit in the same transaction.</param>
    /// <param name="updatedAtUtc">Current UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if the lease remained valid and the checkpoint committed; otherwise <see langword="false"/>.</returns>
    Task<bool> TryAdvanceCheckpointAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        string nextStage,
        string checkpointJson,
        JobEffectReceiptRecord? effectReceipt,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Retrieves a previously recorded idempotent side-effect receipt for replay safety (<c>H14</c>).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="jobId">Target job UUIDv7 identifier.</param>
    /// <param name="stepKey">Deterministic step key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The stored <see cref="JobEffectReceiptRecord"/>, or <see langword="null"/>.</returns>
    Task<JobEffectReceiptRecord?> GetEffectReceiptAsync(
        Guid userId,
        Guid jobId,
        string stepKey,
        CancellationToken ct);

    /// <summary>
    /// Atomically persists the verified outbound response into <c>verified_response_outbox_json</c> and transitions the job to
    /// <see cref="BackgroundJobStatus.ReadyToDeliver"/> prior to network transmission (<c>H15</c>).
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="jobId">Target job UUIDv7 identifier.</param>
    /// <param name="expectedLeaseGeneration">Expected fencing token.</param>
    /// <param name="outboxJson">Serialized verified response payload JSON.</param>
    /// <param name="updatedAtUtc">Current UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if staged under a valid lease; otherwise <see langword="false"/>.</returns>
    Task<bool> TryStageReadyToDeliverAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        string outboxJson,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Marks a <see cref="BackgroundJobStatus.ReadyToDeliver"/> job as <see cref="BackgroundJobStatus.Completed"/> after outbound Telegram delivery.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="jobId">Target job UUIDv7 identifier.</param>
    /// <param name="expectedLeaseGeneration">Expected fencing token.</param>
    /// <param name="deliveredMessageId">Optional delivered Telegram message ID.</param>
    /// <param name="completedAtUtc">Completion UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if finalized; otherwise <see langword="false"/>.</returns>
    Task<bool> TryMarkCompletedAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        int? deliveredMessageId,
        DateTimeOffset completedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Cancels active jobs in a specific <c>(TelegramChatId, MessageThreadId)</c> upon user <c>Stop</c> or <c>/cancel</c>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="telegramChatId">Target chat ID.</param>
    /// <param name="messageThreadId">Target thread ID.</param>
    /// <param name="cancelledAtUtc">Cancellation UTC timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number of jobs transitioned to <see cref="BackgroundJobStatus.CancelledByUser"/>.</returns>
    Task<int> CancelActiveJobsInThreadAsync(
        Guid userId,
        long telegramChatId,
        int messageThreadId,
        DateTimeOffset cancelledAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Transitions a running job into <see cref="BackgroundJobStatus.AwaitingUserInput"/> while releasing its active worker lease (<c>SPEC-13</c> Section 5.1, <c>F5</c>).
    /// </summary>
    Task<bool> TryParkAwaitingUserInputAsync(
        Guid userId,
        Guid jobId,
        long expectedLeaseGeneration,
        string nextStage,
        string checkpointJson,
        string pendingElicitationJson,
        DateTimeOffset elicitationExpiresAtUtc,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Transitions a job to <see cref="BackgroundJobStatus.CancelledAuthRevoked"/> or <see cref="BackgroundJobStatus.Failed"/>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="jobId">Target job UUIDv7 identifier.</param>
    /// <param name="terminalStatus">Terminal status (<see cref="BackgroundJobStatus.CancelledAuthRevoked"/> or <see cref="BackgroundJobStatus.Failed"/>).</param>
    /// <param name="stageReason">Non-PHI terminal stage diagnostic code.</param>
    /// <param name="terminatedAtUtc">UTC termination timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous update.</returns>
    Task MarkTerminatedAsync(
        Guid userId,
        Guid jobId,
        BackgroundJobStatus terminalStatus,
        string stageReason,
        DateTimeOffset terminatedAtUtc,
        CancellationToken ct);
}
