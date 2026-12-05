using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Represents a purpose-isolated <c>CopilotSession</c> binding row in <c>medical.db.copilot_sessions</c> enforcing <c>UNIQUE (PatientId, SessionPurpose)</c>.
/// </summary>
/// <param name="SessionBindingId">Canonical UUIDv7 binding identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="SessionPurpose">Isolated capability purpose (<see cref="TopicPurpose.Clinical"/>, <see cref="TopicPurpose.PersonalTrainer"/>, <see cref="TopicPurpose.Nutritionist"/>, or <see cref="TopicPurpose.Diabetologist"/>).</param>
/// <param name="CopilotSessionId">Active <c>Microsoft.Copilot.SDK</c> session identifier.</param>
/// <param name="PreviousCopilotSessionId">Prior session identifier preserved when rotated across the 18th-birthday pediatric-to-adult transition.</param>
/// <param name="SessionState">Current session lifecycle state.</param>
/// <param name="ClinicalModeSnapshot">Clinical mode (<c>Pediatric</c> vs <c>Adult</c>) active when the session was initialized or last rotated.</param>
/// <param name="LastUserLanguageTag">Most recently detected user turn BCP-47 language tag (fallback for captionless PDF uploads).</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
/// <param name="LastTurnAtUtc">UTC timestamp of the latest completed turn.</param>
/// <param name="RotatedAtUtc">Optional UTC timestamp of the most recent pediatric-to-adult session rotation.</param>
/// <param name="ClosedAtUtc">Optional UTC timestamp when closed.</param>
public sealed record CopilotSessionBinding(
    Guid SessionBindingId,
    Guid PatientId,
    TopicPurpose SessionPurpose,
    string CopilotSessionId,
    string? PreviousCopilotSessionId,
    CopilotSessionState SessionState,
    ClinicalMode ClinicalModeSnapshot,
    string LastUserLanguageTag,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastTurnAtUtc,
    DateTimeOffset? RotatedAtUtc,
    DateTimeOffset? ClosedAtUtc);
