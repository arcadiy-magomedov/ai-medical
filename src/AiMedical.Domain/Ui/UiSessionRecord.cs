using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Immutable domain snapshot of a <c>medical.db.ui_sessions</c> row (<c>SPEC-13</c> Section 6).
/// </summary>
/// <param name="UiSessionId">Canonical UUIDv7 session identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="ParentJobId">Optional linked <c>background_jobs.job_id</c>.</param>
/// <param name="BoundExtractionId">Optional linked <c>extractions.extraction_id</c>.</param>
/// <param name="BoundRoutineId">Optional linked <c>training_routines.routine_id</c>.</param>
/// <param name="TelegramChatId">Originating private Telegram chat ID.</param>
/// <param name="MessageThreadId">Originating Forum Topic ID.</param>
/// <param name="AuthenticatingBotUserId">Pinned authenticating bot user ID.</param>
/// <param name="TopicPurpose">Isolated <see cref="Primitives.TopicPurpose"/>.</param>
/// <param name="Mode">Surface interaction mode.</param>
/// <param name="PrimaryKind">Primary UI block kind.</param>
/// <param name="MailboxId">Opaque relay mailbox identifier.</param>
/// <param name="BootKeyB64">Base64url 256-bit <c>K_boot</c> seed.</param>
/// <param name="SurfaceRev">Monotonic surface revision (<c>&gt;= 1</c>).</param>
/// <param name="SurfaceSpecJson">Serialized <see cref="UiSurfaceSpecDto"/> JSON.</param>
/// <param name="CurrentStateJson">Serialized current session state JSON.</param>
/// <param name="TelegramMessageId">Optional delivered Telegram card message ID.</param>
/// <param name="LastProcessedSeq">Highest contiguous client event sequence committed.</param>
/// <param name="LastPublishedRelayEpoch">Last relay epoch under which this mailbox was registered.</param>
/// <param name="Status">Current <see cref="UiSessionStatus"/>.</param>
/// <param name="CreatedAtUtc">Creation UTC timestamp.</param>
/// <param name="ExpiresAtUtc">Expiration UTC timestamp.</param>
/// <param name="UpdatedAtUtc">Last update UTC timestamp.</param>
public sealed record UiSessionRecord(
    Guid UiSessionId,
    Guid PatientId,
    Guid? ParentJobId,
    Guid? BoundExtractionId,
    Guid? BoundRoutineId,
    long TelegramChatId,
    int MessageThreadId,
    long AuthenticatingBotUserId,
    TopicPurpose TopicPurpose,
    UiSurfaceMode Mode,
    UiPrimaryKind PrimaryKind,
    string MailboxId,
    string BootKeyB64,
    int SurfaceRev,
    string SurfaceSpecJson,
    string CurrentStateJson,
    int? TelegramMessageId,
    int LastProcessedSeq,
    string? LastPublishedRelayEpoch,
    UiSessionStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset UpdatedAtUtc);
