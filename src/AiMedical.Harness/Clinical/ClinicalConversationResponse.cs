using System.Text.Json.Serialization;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ui;

namespace AiMedical.Harness.Clinical;

/// <summary>Only <see cref="Reply"/> is public content; the host owns checkpoint and workflow persistence.</summary>
/// <param name="Reply">Patient-facing response.</param>
/// <param name="Conversation">Server-only memory checkpoint.</param>
/// <param name="PrepareReview">Request asynchronous read-only planning after confirmed delivery.</param>
/// <param name="PendingIntakeForm">Optional structured input request for capable hosts.</param>
/// <param name="CheckpointedTriagePlan">Private routing checkpoint.</param>
public sealed record ClinicalConversationResponse(
    ClinicalReply Reply,
    [property: JsonIgnore] ClinicalConversationState? Conversation,
    [property: JsonIgnore] bool PrepareReview = false,
    [property: JsonIgnore] IntakeFormRequestDto? PendingIntakeForm = null,
    [property: JsonIgnore] ClinicalTriagePlanDto? CheckpointedTriagePlan = null)
{
    /// <summary>Non-identifying classification for host-side delivery latency.</summary>
    [JsonIgnore]
    public ClinicalReplyRoute Route { get; init; }
}
