namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents an immutable append-only audit row in <c>control.db.security_audit_events</c> (strictly zero PHI).
/// </summary>
/// <param name="EventId">Monotonic SQLite primary key identifier.</param>
/// <param name="OccurredAtUtc">UTC timestamp when the security event occurred.</param>
/// <param name="EventType">Canonical security event classification.</param>
/// <param name="Outcome">Authorization or guard outcome.</param>
/// <param name="ActorKind">Principal category that triggered the event.</param>
/// <param name="UserId">Optional tenant UUIDv7 identifier.</param>
/// <param name="TelegramUserId">Optional Telegram user ID.</param>
/// <param name="TelegramChatId">Optional Telegram chat ID.</param>
/// <param name="MessageThreadId">Optional normalized Telegram thread ID.</param>
/// <param name="PatientId">Optional patient UUIDv7 identifier.</param>
/// <param name="DetailsJson">Non-PHI JSON object payload (defaults to <c>"{}"</c>).</param>
public sealed record SecurityAuditEventRecord(
    long EventId,
    DateTimeOffset OccurredAtUtc,
    SecurityAuditEventType EventType,
    SecurityAuditOutcome Outcome,
    SecurityAuditActorKind ActorKind,
    Guid? UserId,
    long? TelegramUserId,
    long? TelegramChatId,
    int? MessageThreadId,
    Guid? PatientId,
    string DetailsJson = "{}");
