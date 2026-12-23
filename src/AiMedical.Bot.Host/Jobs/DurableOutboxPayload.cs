using AiMedical.Domain.Observability;
using AiMedical.Harness.Clinical;

namespace AiMedical.Bot.Host.Jobs;

/// <summary>
/// Verified outbound Telegram payload committed to <c>background_jobs.verified_response_outbox_json</c>
/// (<c>status = 'ready_to_deliver'</c>) prior to network transmission (<c>SPEC-11</c> H15, <c>SPEC-13</c> Section 3).
/// </summary>
/// <param name="FormattedMarkdown">Verified Rich Markdown message body.</param>
/// <param name="RequestedChartLoincCodes">Optional LOINC codes for in-memory PNG trend charts.</param>
/// <param name="ProtectContent">Whether Telegram content-forwarding protection is enabled.</param>
/// <param name="WebAppButtonText">Optional localized Telegram Mini App button label.</param>
/// <param name="WebAppLaunchUrl">Optional Two-Phase E2EE Mini App HTTPS launch URL (<c>#m=...&amp;k=...</c>).</param>
/// <param name="AttachedUiSessionId">Optional <c>ui_sessions.ui_session_id</c> linked to the delivered message.</param>
internal sealed record DurableOutboxPayload(
    string FormattedMarkdown,
    IReadOnlyList<string> RequestedChartLoincCodes,
    bool ProtectContent = true,
    string? WebAppButtonText = null,
    string? WebAppLaunchUrl = null,
    Guid? AttachedUiSessionId = null)
{
    /// <summary>Private checkpoint; only completed deliveries can seed a subsequent turn.</summary>
    public ClinicalConversationState? Conversation { get; init; }

    /// <summary>Identifier of a private plan preparation job created only when the question is delivered.</summary>
    public Guid? ReviewJobId { get; init; }

    /// <summary>Outstanding review from an earlier turn. Never enqueue this job twice.</summary>
    public Guid? PendingReviewId { get; init; }

    public ClinicalReplyRoute Route { get; init; }

    public DateTimeOffset? ReceivedAtUtc { get; init; }

    internal static DurableOutboxPayload FromClinicalReply(
        string markdown, ClinicalConversationResponse result, DateTimeOffset receivedAtUtc, Guid? pendingReviewId, Guid? previousConcernId)
    {
        string[] charts = result.Reply.RequestedCharts
            .Select(static c => c.LoincCode?.Value)
            .OfType<string>()
            .Where(static code => !string.IsNullOrWhiteSpace(code))
            .ToArray();
        return new DurableOutboxPayload(markdown, charts)
        {
            Conversation = result.Conversation,
            Route = result.Route,
            ReceivedAtUtc = receivedAtUtc,
            ReviewJobId = result.PrepareReview ? Domain.Primitives.UuidV7.NewUuidV7(receivedAtUtc) : null,
            PendingReviewId = !result.PrepareReview && result.Route is ClinicalReplyRoute.Dialogue or ClinicalReplyRoute.FollowUp or ClinicalReplyRoute.LabLookup
                && result.Conversation?.ConcernId == previousConcernId ? pendingReviewId : null,
        };
    }
}
