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
    Guid? AttachedUiSessionId = null);
