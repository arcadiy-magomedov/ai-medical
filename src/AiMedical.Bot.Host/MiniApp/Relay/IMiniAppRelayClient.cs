using AiMedical.Domain.Ui;

namespace AiMedical.Bot.Host.MiniApp.Relay;

/// <summary>
/// Outbound-only HTTPS transport port from <c>AiMedical.Bot.Host</c> to the stateless <c>E2EE-UI-v2</c> ciphertext relay (<c>SPEC-13</c> Sections 2 &amp; 7).
/// </summary>
internal interface IMiniAppRelayClient
{
    /// <summary>
    /// Provisions or refreshes zero-PHI mailbox metadata (<c>PUT /v1/mailboxes/{mailboxId}</c>).
    /// </summary>
    Task<string?> ProvisionMailboxAsync(
        string mailboxId,
        RelayProvisionMailboxRequestDto request,
        CancellationToken ct);

    /// <summary>
    /// Immediately deletes a mailbox and all buffered frames (<c>DELETE /v1/mailboxes/{mailboxId}</c>; <c>F2</c>).
    /// </summary>
    Task DeleteMailboxAsync(
        string mailboxId,
        CancellationToken ct);

    /// <summary>
    /// Publishes an encrypted Phase 2 <see cref="SurfaceFrameDto"/> or <c>403</c> rejection for a specific <paramref name="launchNonceB64"/>.
    /// </summary>
    Task PublishSurfaceAsync(
        string mailboxId,
        string launchNonceB64,
        RelaySurfacePublishRequestDto request,
        CancellationToken ct);

    /// <summary>
    /// Publishes a per-mailbox durable sequence receipt or <c>409</c> gap/conflict notice (<c>POST /v1/mailboxes/{mailboxId}/ack</c>).
    /// </summary>
    Task PublishAckAsync(
        string mailboxId,
        RelayMailboxAckRequestDto request,
        CancellationToken ct);

    /// <summary>
    /// Executes an outbound long-poll (<c>GET /v1/host/events</c>), acknowledging <paramref name="ackRelaySeq"/> under <paramref name="knownEpoch"/>.
    /// </summary>
    Task<RelayHostPollResponseDto> PollEventsAsync(
        long ackRelaySeq,
        string? knownEpoch,
        int waitSeconds,
        CancellationToken ct);
}
