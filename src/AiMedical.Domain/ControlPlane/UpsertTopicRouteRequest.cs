using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Request contract for creating or re-binding a purpose-isolated topic route in <c>control.db.topic_patient_routes</c>.
/// </summary>
/// <param name="RouteId">Canonical UUIDv7 route identifier.</param>
/// <param name="UserId">Owning account UUIDv7 identifier.</param>
/// <param name="TelegramChatId">Bound positive private Telegram chat ID.</param>
/// <param name="MessageThreadId">Normalized thread ID (<c>0</c> only for <c>Clinical</c> <c>Self</c>; <c>&gt; 0</c> for all <c>PersonalTrainer</c> and dependant <c>Clinical</c> routes).</param>
/// <param name="PatientId">Target patient UUIDv7 identifier.</param>
/// <param name="Relationship">Target patient's household relationship used to enforce thread assignment rules.</param>
/// <param name="TopicPurpose">Capability purpose (<see cref="TopicPurpose.Clinical"/> or <see cref="TopicPurpose.PersonalTrainer"/>).</param>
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
