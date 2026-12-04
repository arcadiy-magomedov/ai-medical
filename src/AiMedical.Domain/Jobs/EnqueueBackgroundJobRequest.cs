using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Jobs;

/// <summary>
/// Parameters for idempotently enqueuing a durable background job in <c>medical.db.background_jobs</c> (<c>SPEC-11</c> H13).
/// </summary>
/// <param name="JobId">Candidate UUIDv7 job identifier.</param>
/// <param name="PatientId">Target patient UUIDv7 identifier.</param>
/// <param name="SourceUpdateId">Originating Telegram <c>update_id</c>.</param>
/// <param name="InitiatingTelegramUserId">Telegram user ID that initiated the job.</param>
/// <param name="TelegramChatId">Private Telegram chat ID.</param>
/// <param name="MessageThreadId">Target Forum Topic thread ID.</param>
/// <param name="RouteId">Optional bound route UUIDv7 identifier.</param>
/// <param name="TopicPurpose">Bound <see cref="TopicPurpose"/>.</param>
/// <param name="DedicatedBotUserId">Optional dedicated Managed Specialist Bot user ID.</param>
/// <param name="AuthAllowlistRevision">Control-plane allowlist revision at acceptance.</param>
/// <param name="JobKind">Workload category.</param>
/// <param name="InputEnvelopeJson">Immutable serialized input envelope JSON.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
public sealed record EnqueueBackgroundJobRequest(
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
    BackgroundJobKind JobKind,
    string InputEnvelopeJson,
    DateTimeOffset CreatedAtUtc);
