using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents a durable control-plane inbox row awaiting or having completed relay into <c>medical.db.background_jobs</c> (<c>SPEC-11</c> H13).
/// </summary>
/// <param name="InboxId">Primary key matching <c>processed_updates.update_id</c>.</param>
/// <param name="UserId">Owning account UUIDv7 identifier.</param>
/// <param name="PatientId">Target patient UUIDv7 identifier.</param>
/// <param name="RouteId">Optional bound route UUIDv7 identifier.</param>
/// <param name="TopicPurpose">Target <see cref="TopicPurpose"/>.</param>
/// <param name="AllowlistRevision">Allowlist revision at acceptance time.</param>
/// <param name="EnvelopeJson">Serialized immutable input envelope JSON.</param>
/// <param name="RelayStatus">Current <see cref="InboundInboxRelayStatus"/>.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="UpdatedAtUtc">UTC last status update timestamp.</param>
public sealed record InboundUpdateInboxRecord(
    long InboxId,
    Guid UserId,
    Guid PatientId,
    Guid? RouteId,
    TopicPurpose TopicPurpose,
    long AllowlistRevision,
    string EnvelopeJson,
    InboundInboxRelayStatus RelayStatus,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);
