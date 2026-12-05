using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Jobs;

/// <summary>
/// Immutable snapshot of a row in <c>medical.db.background_jobs</c> (<c>SPEC-11</c> Part C).
/// </summary>
/// <param name="JobId">Canonical UUIDv7 job identifier.</param>
/// <param name="PatientId">Target patient UUIDv7 identifier.</param>
/// <param name="SourceUpdateId">Originating Telegram <c>update_id</c> (<c>0</c> for internal coalesced jobs).</param>
/// <param name="InitiatingTelegramUserId">Telegram user ID that initiated the job.</param>
/// <param name="TelegramChatId">Target private Telegram chat ID.</param>
/// <param name="MessageThreadId">Target Forum Topic thread ID (<c>0</c> for root).</param>
/// <param name="RouteId">Optional bound <c>topic_patient_routes.route_id</c>.</param>
/// <param name="TopicPurpose">Bound <see cref="TopicPurpose"/>.</param>
/// <param name="DedicatedBotUserId">Optional dedicated Managed Specialist Bot user ID.</param>
/// <param name="AuthAllowlistRevision">Control-plane allowlist revision captured at acceptance.</param>
/// <param name="VaultMutationSeqAtStart">Patient vault mutation sequence captured at job creation.</param>
/// <param name="JobKind">Workload category.</param>
/// <param name="JobStatus">Current lifecycle state.</param>
/// <param name="CurrentStage">Current stage checkpoint key.</param>
/// <param name="InputEnvelopeJson">Immutable serialized input envelope JSON.</param>
/// <param name="CheckpointJson">Serialized intermediate checkpoint state JSON.</param>
/// <param name="PendingElicitationJson">Optional serialized mid-turn elicitation prompt JSON.</param>
/// <param name="ElicitationExpiresAtUtc">Optional expiration deadline for pending elicitation.</param>
/// <param name="VerifiedResponseOutboxJson">Optional verified outbound reply payload JSON (<see cref="BackgroundJobStatus.ReadyToDeliver"/>).</param>
/// <param name="DeliveredMessageId">Optional delivered Telegram message ID.</param>
/// <param name="LeaseOwnerId">Current worker lease owner identifier.</param>
/// <param name="LeaseGeneration">Monotonic fencing token incremented on every claim.</param>
/// <param name="LeaseExpiresAtUtc">Optional UTC expiration timestamp of the active worker lease.</param>
/// <param name="ProgressMessageId">Optional live progress message ID.</param>
/// <param name="AttemptCount">Number of execution attempts.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="UpdatedAtUtc">UTC last modification timestamp.</param>
/// <param name="CompletedAtUtc">Optional UTC completion timestamp.</param>
public sealed record BackgroundJobRecord(
    Guid JobId,
    Guid PatientId,
    long SourceUpdateId,
    long InitiatingTelegramUserId,
    long TelegramChatId,
    int MessageThreadId,
    Guid? RouteId,
    TopicPurpose TopicPurpose,
    long? DedicatedBotUserId,
    long AuthAllowlistRevision,
    long VaultMutationSeqAtStart,
    BackgroundJobKind JobKind,
    BackgroundJobStatus JobStatus,
    string CurrentStage,
    string InputEnvelopeJson,
    string CheckpointJson,
    string? PendingElicitationJson,
    DateTimeOffset? ElicitationExpiresAtUtc,
    string? VerifiedResponseOutboxJson,
    int? DeliveredMessageId,
    string? LeaseOwnerId,
    long LeaseGeneration,
    DateTimeOffset? LeaseExpiresAtUtc,
    int? ProgressMessageId,
    int AttemptCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc);
