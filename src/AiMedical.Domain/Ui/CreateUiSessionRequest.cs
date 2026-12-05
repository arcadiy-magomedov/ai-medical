using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Parameters for inserting a new <c>medical.db.ui_sessions</c> row (<c>SPEC-13</c> Section 6).
/// </summary>
/// <param name="UiSessionId">Canonical UUIDv7 session identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="ParentJobId">Optional linked <c>background_jobs.job_id</c>.</param>
/// <param name="BoundExtractionId">Optional linked <c>extractions.extraction_id</c>.</param>
/// <param name="BoundRoutineId">Optional linked <c>training_routines.routine_id</c>.</param>
/// <param name="TelegramChatId">Originating private Telegram chat ID.</param>
/// <param name="MessageThreadId">Originating Forum Topic ID (<c>0</c> for General).</param>
/// <param name="AuthenticatingBotUserId">Pinned bot user ID (<c>0</c> for coordinator bot, <c>&gt; 0</c> for managed specialist bot).</param>
/// <param name="TopicPurpose">Isolated <see cref="Primitives.TopicPurpose"/>.</param>
/// <param name="Mode">Surface interaction mode.</param>
/// <param name="PrimaryKind">Primary UI block kind.</param>
/// <param name="MailboxId">Base64url 128-bit mailbox ID (<c>22</c> chars).</param>
/// <param name="BootKeyB64">Base64url 256-bit <c>K_boot</c> seed.</param>
/// <param name="SurfaceSpecJson">Serialized <see cref="UiSurfaceSpecDto"/> JSON.</param>
/// <param name="CurrentStateJson">Initial serialized state JSON.</param>
/// <param name="InitialStatus">Initial <see cref="UiSessionStatus"/>.</param>
/// <param name="CreatedAtUtc">Creation UTC timestamp.</param>
/// <param name="ExpiresAtUtc">Expiration UTC timestamp.</param>
public sealed record CreateUiSessionRequest(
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
    string SurfaceSpecJson,
    string CurrentStateJson,
    UiSessionStatus InitialStatus,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc);
