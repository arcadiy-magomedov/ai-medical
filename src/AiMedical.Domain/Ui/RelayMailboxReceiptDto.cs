using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Latest durable host receipt returned to Mini App clients via <c>GET /v1/mailboxes/{mailboxId}/receipt</c>.
/// </summary>
/// <param name="DurableAckSeq">Highest contiguous <c>seq</c> durably committed in SQLCipher.</param>
/// <param name="Status">Latest session status token.</param>
/// <param name="Outcome">Latest event evaluation outcome (<c>ok</c>, <c>gap_detected</c>, <c>conflict_needs_resync</c>, <c>rejected</c>).</param>
/// <param name="ExpectedSeq">Expected next sequence number.</param>
/// <param name="ResyncSurfaceFrame">Optional encrypted surface snapshot on conflict.</param>
public sealed record RelayMailboxReceiptDto(
    [property: JsonPropertyName("durableAckSeq")] int DurableAckSeq,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("expectedSeq")] int? ExpectedSeq = null,
    [property: JsonPropertyName("resyncSurfaceFrame")] SurfaceFrameDto? ResyncSurfaceFrame = null);
