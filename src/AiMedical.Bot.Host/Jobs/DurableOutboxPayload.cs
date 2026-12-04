namespace AiMedical.Bot.Host.Jobs;

/// <summary>
/// Verified outbound Telegram payload committed to <c>background_jobs.verified_response_outbox_json</c>
/// (<c>status = 'ready_to_deliver'</c>) prior to network transmission (<c>SPEC-11</c> H15).
/// </summary>
/// <param name="FormattedMarkdown">Verified Rich Markdown message body.</param>
/// <param name="RequestedChartLoincCodes">Optional LOINC codes for in-memory PNG trend charts.</param>
/// <param name="ProtectContent">Whether Telegram content-forwarding protection is enabled.</param>
internal sealed record DurableOutboxPayload(
    string FormattedMarkdown,
    IReadOnlyList<string> RequestedChartLoincCodes,
    bool ProtectContent = true);
