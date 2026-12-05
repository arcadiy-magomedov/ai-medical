using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Per-mailbox durable sequence acknowledgement and conflict/gap receipt posted by <c>Bot.Host</c> to <c>POST /v1/mailboxes/{mailboxId}/ack</c> (<c>F8</c>, <c>F9</c>).
/// </summary>
/// <param name="DurableAckSeq">Highest contiguous <c>seq</c> durably committed in SQLCipher (<c>ui_sessions.last_processed_seq</c>).</param>
/// <param name="Status">Wire status token of the session.</param>
/// <param name="Outcome">Outcome token (<c>ok</c>, <c>gap_detected</c>, <c>conflict_needs_resync</c>, <c>rejected</c>).</param>
/// <param name="ExpectedSeq">Authoritative next expected <c>seq</c> (<c>last_processed_seq + 1</c>).</param>
/// <param name="ResyncSurfaceFrame">Optional encrypted surface snapshot for split-tab <c>409</c> resynchronization.</param>
public sealed record RelayMailboxAckRequestDto(
    [property: JsonPropertyName("durableAckSeq")] int DurableAckSeq,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("expectedSeq")] int? ExpectedSeq = null,
    [property: JsonPropertyName("resyncSurfaceFrame")] SurfaceFrameDto? ResyncSurfaceFrame = null);
