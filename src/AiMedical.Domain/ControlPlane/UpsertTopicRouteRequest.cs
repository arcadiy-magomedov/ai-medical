using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Request contract for creating or re-binding a purpose-isolated topic route in <c>control.db.topic_patient_routes</c>.
/// </summary>
/// <param name="RouteId">Canonical UUIDv7 route identifier.</param>
/// <param name="UserId">Owning account UUIDv7 identifier.</param>
/// <param name="TelegramChatId">Bound positive private Telegram chat ID.</param>
/// <param name="MessageThreadId">Normalized thread ID (<c>0</c> for single private chat; <c>&gt; 0</c> for legacy topic threads).</param>
/// <param name="PatientId">Target patient UUIDv7 identifier.</param>
/// <param name="Relationship">Target patient's household relationship.</param>
/// <param name="TopicPurpose">Capability purpose (<see cref="TopicPurpose.Clinical"/>).</param>
/// <param name="TimestampUtc">UTC operation timestamp.</param>
public sealed record UpsertTopicRouteRequest(
    Guid RouteId,
    Guid UserId,
    long TelegramChatId,
    int MessageThreadId,
    Guid PatientId,
    PatientRelationship Relationship,
    TopicPurpose TopicPurpose,
    DateTimeOffset TimestampUtc);
