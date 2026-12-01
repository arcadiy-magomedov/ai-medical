using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents a purpose-isolated route in <c>control.db.topic_patient_routes</c> mapping <c>(TelegramChatId, MessageThreadId) -&gt; (UserId, PatientId, TopicPurpose)</c>.
/// </summary>
public sealed record TopicPatientRouteRecord
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TopicPatientRouteRecord"/> record and enforces ADR-009/010 thread-purpose invariants.
    /// </summary>
    /// <param name="routeId">Canonical UUIDv7 route identifier.</param>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="telegramChatId">Positive private Telegram chat ID.</param>
    /// <param name="messageThreadId">Normalized thread ID (<c>0</c> exclusively for <c>Self</c> <see cref="TopicPurpose.Clinical"/>; <c>&gt; 0</c> for all <see cref="TopicPurpose.PersonalTrainer"/> and dependant <see cref="TopicPurpose.Clinical"/> Forum Topics).</param>
    /// <param name="patientId">Target patient UUIDv7 identifier.</param>
    /// <param name="topicPurpose">Bound capability purpose (<see cref="TopicPurpose.Clinical"/> or <see cref="TopicPurpose.PersonalTrainer"/>).</param>
    /// <param name="routeStatus">Current route lifecycle status.</param>
    /// <param name="createdAtUtc">UTC creation timestamp.</param>
    /// <param name="updatedAtUtc">UTC last-updated timestamp.</param>
    public TopicPatientRouteRecord(
        Guid routeId,
        Guid userId,
        long telegramChatId,
        int messageThreadId,
        Guid patientId,
        TopicPurpose topicPurpose,
        TopicRouteStatus routeStatus,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        if (routeId == Guid.Empty)
        {
            throw new ArgumentException("RouteId must not be empty.", nameof(routeId));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("UserId must not be empty.", nameof(userId));
        }

        if (patientId == Guid.Empty)
        {
            throw new ArgumentException("PatientId must not be empty.", nameof(patientId));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(telegramChatId, 0);
        ValidateThreadForPurpose(messageThreadId, topicPurpose);

        RouteId = routeId;
        UserId = userId;
        TelegramChatId = telegramChatId;
        MessageThreadId = messageThreadId;
        PatientId = patientId;
        TopicPurpose = topicPurpose;
        RouteStatus = routeStatus;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
    }

    /// <summary>
    /// Gets the canonical UUIDv7 route identifier.
    /// </summary>
    public Guid RouteId { get; }

    /// <summary>
    /// Gets the owning account UUIDv7 identifier.
    /// </summary>
    public Guid UserId { get; }

    /// <summary>
    /// Gets the positive private Telegram chat ID.
    /// </summary>
    public long TelegramChatId { get; }

    /// <summary>
    /// Gets the normalized Telegram message thread ID (<c>0</c> for General clinical <c>Self</c>; <c>&gt; 0</c> for Forum Topics).
    /// </summary>
    public int MessageThreadId { get; }

    /// <summary>
    /// Gets the target patient UUIDv7 identifier.
    /// </summary>
    public Guid PatientId { get; }

    /// <summary>
    /// Gets the bound <see cref="TopicPurpose"/> (<c>Clinical</c> or <c>PersonalTrainer</c>).
    /// </summary>
    public TopicPurpose TopicPurpose { get; }

    /// <summary>
    /// Gets the route status (<c>Active</c> or <c>Archived</c>).
    /// </summary>
    public TopicRouteStatus RouteStatus { get; }

    /// <summary>
    /// Gets the UTC timestamp when the route was created.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; }

    /// <summary>
    /// Gets the UTC timestamp when the route was last updated.
    /// </summary>
    public DateTimeOffset UpdatedAtUtc { get; }

    /// <summary>
    /// Validates <paramref name="messageThreadId"/> against <paramref name="topicPurpose"/> (enforcing <c>messageThreadId &gt; 0</c> for all <see cref="TopicPurpose.PersonalTrainer"/> routes).
    /// </summary>
    /// <param name="messageThreadId">The candidate normalized Telegram message thread ID.</param>
    /// <param name="topicPurpose">The target topic capability purpose.</param>
    public static void ValidateThreadForPurpose(int messageThreadId, TopicPurpose topicPurpose)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(messageThreadId);

        if (topicPurpose == TopicPurpose.PersonalTrainer && messageThreadId == 0)
        {
            throw new ArgumentException(
                "PersonalTrainer routes must bind to a dedicated Forum Topic with MessageThreadId > 0 (General thread 0 is reserved exclusively for Self Clinical).",
                nameof(messageThreadId));
        }
    }

    /// <summary>
    /// Validates <paramref name="messageThreadId"/> against both <paramref name="topicPurpose"/> and <paramref name="relationship"/>:
    /// <c>MessageThreadId == 0</c> is valid exclusively for <see cref="TopicPurpose.Clinical"/> + <see cref="PatientRelationship.Self"/>,
    /// while <c>MessageThreadId &gt; 0</c> is required for all <see cref="TopicPurpose.PersonalTrainer"/> and dependant <see cref="TopicPurpose.Clinical"/> routes.
    /// </summary>
    /// <param name="messageThreadId">The candidate normalized Telegram message thread ID.</param>
    /// <param name="topicPurpose">The target topic capability purpose.</param>
    /// <param name="relationship">The patient's household relationship.</param>
    public static void ValidateThreadAssignment(
        int messageThreadId,
        TopicPurpose topicPurpose,
        PatientRelationship relationship)
    {
        ValidateThreadForPurpose(messageThreadId, topicPurpose);

        if (relationship == PatientRelationship.Self && topicPurpose == TopicPurpose.Clinical)
        {
            if (messageThreadId != 0)
            {
                throw new ArgumentException(
                    "Primary Self Clinical route must bind exclusively to General thread MessageThreadId == 0.",
                    nameof(messageThreadId));
            }

            return;
        }

        if (messageThreadId <= 0)
        {
            throw new ArgumentException(
                "Dependant Clinical routes and all PersonalTrainer routes require a dedicated Forum Topic with MessageThreadId > 0.",
                nameof(messageThreadId));
        }
    }
}
