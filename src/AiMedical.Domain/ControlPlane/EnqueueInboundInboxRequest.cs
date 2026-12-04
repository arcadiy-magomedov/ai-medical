using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Parameters for atomically recording a deduplicated Telegram update and its durable relay inbox envelope in <c>control.db</c> (<c>SPEC-11</c> H13).
/// </summary>
/// <param name="UpdateId">Telegram <c>update_id</c> (or namespaced managed-bot update ID).</param>
/// <param name="TelegramChatId">Private Telegram chat ID.</param>
/// <param name="UserId">Owning account UUIDv7 identifier.</param>
/// <param name="PatientId">Target patient UUIDv7 identifier.</param>
/// <param name="RouteId">Optional resolved <c>topic_patient_routes.route_id</c>.</param>
/// <param name="TopicPurpose">Target <see cref="TopicPurpose"/>.</param>
/// <param name="AllowlistRevision">Captured <c>control_state.allowlist_revision</c> at acceptance.</param>
/// <param name="EnvelopeJson">Serialized immutable turn envelope JSON.</param>
/// <param name="ReceivedAtUtc">UTC acceptance timestamp.</param>
public sealed record EnqueueInboundInboxRequest(
    long UpdateId,
    long TelegramChatId,
    Guid UserId,
    Guid PatientId,
    Guid? RouteId,
    TopicPurpose TopicPurpose,
    long AllowlistRevision,
    string EnvelopeJson,
    DateTimeOffset ReceivedAtUtc);
