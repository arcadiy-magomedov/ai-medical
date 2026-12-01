namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Input payload for appending a new PHI-free security audit event to <c>control.db.security_audit_events</c>.
/// </summary>
/// <param name="OccurredAtUtc">UTC timestamp supplied by <see cref="TimeProvider"/>.</param>
/// <param name="EventType">Canonical security event classification.</param>
/// <param name="Outcome">Authorization or guard outcome.</param>
/// <param name="ActorKind">Principal category that triggered the event.</param>
/// <param name="UserId">Optional tenant UUIDv7 identifier.</param>
/// <param name="TelegramUserId">Optional Telegram user ID.</param>
/// <param name="TelegramChatId">Optional Telegram chat ID.</param>
/// <param name="MessageThreadId">Optional normalized Telegram thread ID.</param>
/// <param name="PatientId">Optional patient UUIDv7 identifier.</param>
/// <param name="DetailsJson">Non-PHI JSON object payload (defaults to <c>"{}"</c>).</param>
public sealed record NewSecurityAuditEvent(
    DateTimeOffset OccurredAtUtc,
    SecurityAuditEventType EventType,
    SecurityAuditOutcome Outcome,
    SecurityAuditActorKind ActorKind,
    Guid? UserId = null,
    long? TelegramUserId = null,
    long? TelegramChatId = null,
    int? MessageThreadId = null,
    Guid? PatientId = null,
    string DetailsJson = "{}");
