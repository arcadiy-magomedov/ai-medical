using System.Text;
using System.Text.Json;
using AiMedical.Domain.Ui;

namespace AiMedical.MiniApp.Relay;

internal sealed partial class EphemeralRelayStore
{
    private const int MaxPendingOpensPerMailbox = 8;

    /// <summary>
    /// Provisions or updates zero-PHI mailbox metadata (<c>PUT /v1/mailboxes/{mailboxId}</c>).
    /// </summary>
    public (RelayStoreOutcome Outcome, int DurableAckSeq) ProvisionMailbox(
        string mailboxId,
        RelayProvisionMailboxRequestDto request)
    {
        if (!IsValidMailboxId(mailboxId)
            || request is null
            || request.TtlSeconds is < 10 or > 604_800
            || !TryParseSha256Hex(request.ClientCapSha256, out byte[]? capDigest))
        {
            return (RelayStoreOutcome.InvalidPayload, 0);
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        DateTimeOffset expiresUtc = nowUtc.AddSeconds(request.TtlSeconds);

        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (_mailboxes.TryGetValue(mailboxId, out MailboxEntry? existing))
            {
                existing.ClientCapSha256 = capDigest!;
                existing.ExpiresAtUtc = expiresUtc;
                return (RelayStoreOutcome.Ok, existing.LatestReceipt.DurableAckSeq);
            }

            if (_mailboxes.Count >= _options.MaxActiveMailboxes || !TryReserveBytes(MailboxBaseOverheadBytes))
            {
                return (RelayStoreOutcome.BackpressureQuotaExceeded, 0);
            }

            _mailboxes[mailboxId] = new MailboxEntry(capDigest!, expiresUtc, MailboxBaseOverheadBytes);
            return (RelayStoreOutcome.Ok, 0);
        }
    }

    /// <summary>
    /// Immediately purges a mailbox and refunds all buffered bytes (<c>DELETE /v1/mailboxes/{mailboxId}</c>; <c>F2</c>).
    /// </summary>
    public bool DeleteMailbox(string mailboxId)
    {
        if (string.IsNullOrWhiteSpace(mailboxId))
        {
            return false;
        }

        lock (_stateLock)
        {
            return RemoveMailboxLocked(mailboxId);
        }
    }

    /// <summary>
    /// Enqueues a Phase 1 <see cref="OpenFrameDto"/> control handshake after verifying <c>X-Client-Cap</c>.
    /// </summary>
    public RelayStoreOutcome EnqueueOpenHandshake(
        string mailboxId,
        string? clientCapHeader,
        OpenFrameDto? openFrame)
    {
        if (openFrame is null
            || string.IsNullOrWhiteSpace(openFrame.LaunchNonceB64)
            || openFrame.LaunchNonceB64.Length is < 16 or > 44
            || string.IsNullOrWhiteSpace(openFrame.NonceB64)
            || string.IsNullOrWhiteSpace(openFrame.CiphertextB64))
        {
            return RelayStoreOutcome.InvalidPayload;
        }

        long frameBytes = EstimateJsonByteCount(openFrame);
        if (frameBytes > _options.MaxEventFrameBytes)
        {
            return RelayStoreOutcome.InvalidPayload;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (!_mailboxes.TryGetValue(mailboxId, out MailboxEntry? mailbox))
            {
                return RelayStoreOutcome.NotFound;
            }

            if (!VerifyClientCapConstantTime(clientCapHeader, mailbox.ClientCapSha256))
            {
                return RelayStoreOutcome.Forbidden;
            }

            if (mailbox.UnackedOpenCount >= MaxPendingOpensPerMailbox || !TryReserveBytes(frameBytes))
            {
                return RelayStoreOutcome.BackpressureQuotaExceeded;
            }

            long seq = ++_nextRelaySeq;
            if (_hostWakeup.Task.IsCompleted)
            {
                _hostWakeup = CreateWakeupSource();
            }

            var item = new RelayInboundItemDto(seq, "open", mailboxId, OpenFrame: openFrame);
            _inboundQueue[seq] = new QueuedRelayEnvelope(item, frameBytes);
            mailbox.UnackedOpenCount++;
            SignalHostWakeupLocked();
            return RelayStoreOutcome.Ok;
        }
    }

    /// <summary>
    /// Enqueues a Phase 3 <see cref="EventFrameDto"/> (<c>seq &gt;= 1</c>) with strict 32-event non-evicting backpressure (<c>F10</c>, <c>F17</c>).
    /// </summary>
    public (RelayStoreOutcome Outcome, RelayMailboxReceiptDto? Receipt) EnqueueClientEvent(
        string mailboxId,
        string? clientCapHeader,
        EventFrameDto? eventFrame)
    {
        if (eventFrame is null
            || eventFrame.Seq < 1
            || string.IsNullOrWhiteSpace(eventFrame.NonceB64)
            || string.IsNullOrWhiteSpace(eventFrame.CiphertextB64))
        {
            return (RelayStoreOutcome.InvalidPayload, null);
        }

        long frameBytes = EstimateJsonByteCount(eventFrame);
        if (frameBytes > _options.MaxEventFrameBytes)
        {
            return (RelayStoreOutcome.InvalidPayload, null);
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (!_mailboxes.TryGetValue(mailboxId, out MailboxEntry? mailbox))
            {
                return (RelayStoreOutcome.NotFound, null);
            }

            if (!VerifyClientCapConstantTime(clientCapHeader, mailbox.ClientCapSha256))
            {
                return (RelayStoreOutcome.Forbidden, null);
            }

            if (mailbox.UnackedEventCount >= _options.MaxUnackedEventsPerMailbox || !TryReserveBytes(frameBytes))
            {
                return (RelayStoreOutcome.BackpressureQuotaExceeded, null);
            }

            long relaySeq = ++_nextRelaySeq;
            if (_hostWakeup.Task.IsCompleted)
            {
                _hostWakeup = CreateWakeupSource();
            }

            var item = new RelayInboundItemDto(relaySeq, "event", mailboxId, EventFrame: eventFrame);
            _inboundQueue[relaySeq] = new QueuedRelayEnvelope(item, frameBytes);
            mailbox.UnackedEventCount++;
            SignalHostWakeupLocked();
            return (RelayStoreOutcome.Ok, mailbox.LatestReceipt);
        }
    }

    /// <summary>
    /// Publishes a Phase 2 surface frame (or <c>403</c> rejection) into a bounded <c>launchNonceB64</c> slot (<c>max 4</c>, <c>TTL 120s</c>; <c>F20</c>).
    /// </summary>
    public RelayStoreOutcome PublishSurfaceSlot(
        string mailboxId,
        string launchNonceB64,
        RelaySurfacePublishRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(launchNonceB64) || request is null)
        {
            return RelayStoreOutcome.InvalidPayload;
        }

        if (request.Authorized && request.SurfaceFrame is null)
        {
            return RelayStoreOutcome.InvalidPayload;
        }

        long byteSize = request.SurfaceFrame is null ? 64L : EstimateJsonByteCount(request.SurfaceFrame);
        if (byteSize > _options.MaxSurfaceCiphertextBytes)
        {
            return RelayStoreOutcome.InvalidPayload;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (!_mailboxes.TryGetValue(mailboxId, out MailboxEntry? mailbox))
            {
                return RelayStoreOutcome.NotFound;
            }

            return StoreSurfaceSlotLocked(mailbox, launchNonceB64, request, byteSize, nowUtc);
        }
    }

    private RelayStoreOutcome StoreSurfaceSlotLocked(
        MailboxEntry mailbox,
        string launchNonceB64,
        RelaySurfacePublishRequestDto request,
        long byteSize,
        DateTimeOffset nowUtc)
    {
        if (!TryReserveBytes(byteSize))
        {
            return RelayStoreOutcome.BackpressureQuotaExceeded;
        }

        if (mailbox.SurfaceSlots.Remove(launchNonceB64, out SurfaceSlotEntry? previous))
        {
            _ = mailbox.SurfaceSlotOrder.Remove(launchNonceB64);
            ReleaseBytes(previous.ByteSize);
        }
        else if (mailbox.SurfaceSlotOrder.Count >= _options.MaxLaunchNonceSlots)
        {
            string oldestNonce = mailbox.SurfaceSlotOrder[0];
            mailbox.SurfaceSlotOrder.RemoveAt(0);
            if (mailbox.SurfaceSlots.Remove(oldestNonce, out SurfaceSlotEntry? evicted))
            {
                ReleaseBytes(evicted.ByteSize);
            }
        }

        DateTimeOffset slotExp = nowUtc + _options.SurfaceSlotTtl;
        mailbox.SurfaceSlots[launchNonceB64] = new SurfaceSlotEntry(request.Authorized, request.SurfaceFrame, slotExp, byteSize);
        mailbox.SurfaceSlotOrder.Add(launchNonceB64);

        if (mailbox.SurfaceWaiters.TryRemove(launchNonceB64, out TaskCompletionSource<bool>? waiter))
        {
            _ = waiter.TrySetResult(true);
        }

        return RelayStoreOutcome.Ok;
    }

    /// <summary>
    /// Reads or waits up to <paramref name="waitSeconds"/> for a Phase 2 surface slot (<c>GET /v1/mailboxes/{mailboxId}/surface/{launchNonceB64}</c>).
    /// </summary>
    public async Task<(RelayStoreOutcome Outcome, SurfaceFrameDto? Frame)> WaitForSurfaceSlotAsync(
        string mailboxId,
        string launchNonceB64,
        string? clientCapHeader,
        int waitSeconds,
        CancellationToken ct)
    {
        (RelayStoreOutcome immediate, SurfaceFrameDto? frame, TaskCompletionSource<bool>? waiter) =
            InspectSurfaceSlotOrRegisterWaiter(mailboxId, launchNonceB64, clientCapHeader, waitSeconds > 0);
        if (immediate != RelayStoreOutcome.Pending || waiter is null)
        {
            return (immediate, frame);
        }

        TimeSpan timeout = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 25));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            _ = await waiter.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Poll window elapsed cleanly.
        }

        (RelayStoreOutcome afterWait, SurfaceFrameDto? finalFrame, _) =
            InspectSurfaceSlotOrRegisterWaiter(mailboxId, launchNonceB64, clientCapHeader, registerWaiter: false);
        return (afterWait, finalFrame);
    }

    private (RelayStoreOutcome Outcome, SurfaceFrameDto? Frame, TaskCompletionSource<bool>? Waiter) InspectSurfaceSlotOrRegisterWaiter(
        string mailboxId,
        string launchNonceB64,
        string? clientCapHeader,
        bool registerWaiter)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (!_mailboxes.TryGetValue(mailboxId, out MailboxEntry? mailbox))
            {
                return (RelayStoreOutcome.NotFound, null, null);
            }

            if (!VerifyClientCapConstantTime(clientCapHeader, mailbox.ClientCapSha256))
            {
                return (RelayStoreOutcome.Forbidden, null, null);
            }

            if (mailbox.SurfaceSlots.TryGetValue(launchNonceB64, out SurfaceSlotEntry? slot))
            {
                return slot.Authorized && slot.Frame is not null
                    ? (RelayStoreOutcome.Ok, slot.Frame, null)
                    : (RelayStoreOutcome.Forbidden, null, null);
            }

            if (!registerWaiter)
            {
                return (RelayStoreOutcome.Pending, null, null);
            }

            TaskCompletionSource<bool> waiter = mailbox.SurfaceWaiters.GetOrAdd(launchNonceB64, static _ => CreateWakeupSource());
            return (RelayStoreOutcome.Pending, null, waiter);
        }
    }

    /// <summary>
    /// Updates the latest host-verified durable receipt for a mailbox (<c>POST /v1/mailboxes/{mailboxId}/ack</c>).
    /// </summary>
    public RelayStoreOutcome PublishMailboxAck(string mailboxId, RelayMailboxAckRequestDto ack)
    {
        if (ack is null || ack.DurableAckSeq < 0)
        {
            return RelayStoreOutcome.InvalidPayload;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (!_mailboxes.TryGetValue(mailboxId, out MailboxEntry? mailbox))
            {
                return RelayStoreOutcome.NotFound;
            }

            mailbox.LatestReceipt = new RelayMailboxReceiptDto(
                ack.DurableAckSeq,
                ack.Status,
                ack.Outcome,
                ack.ExpectedSeq,
                ack.ResyncSurfaceFrame);
            return RelayStoreOutcome.Ok;
        }
    }

    /// <summary>
    /// Reads the latest durable host receipt for a mailbox (<c>GET /v1/mailboxes/{mailboxId}/receipt</c>).
    /// </summary>
    public (RelayStoreOutcome Outcome, RelayMailboxReceiptDto? Receipt) ReadMailboxReceipt(
        string mailboxId,
        string? clientCapHeader)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (!_mailboxes.TryGetValue(mailboxId, out MailboxEntry? mailbox))
            {
                return (RelayStoreOutcome.NotFound, null);
            }

            if (!VerifyClientCapConstantTime(clientCapHeader, mailbox.ClientCapSha256))
            {
                return (RelayStoreOutcome.Forbidden, null);
            }

            return (RelayStoreOutcome.Ok, mailbox.LatestReceipt);
        }
    }

    /// <summary>
    /// Acknowledges contiguous <c>relaySeq &lt;= ackRelaySeq</c> (when <paramref name="epoch"/> matches <see cref="RelayEpochId"/>)
    /// and returns or waits for unacknowledged inbound items (<c>GET /v1/host/events</c>).
    /// </summary>
    public async Task<RelayHostPollResponseDto> PollHostEventsAsync(
        long ackRelaySeq,
        string? epoch,
        int waitSeconds,
        CancellationToken ct)
    {
        bool epochMismatch = !string.IsNullOrWhiteSpace(epoch)
            && !string.Equals(epoch, RelayEpochId, StringComparison.Ordinal);
        (List<RelayInboundItemDto> immediate, TaskCompletionSource<bool>? wakeup) =
            AcknowledgePrefixAndCollectBatch(ackRelaySeq, epoch, collectWakeupIfEmpty: !epochMismatch && waitSeconds > 0);

        if (immediate.Count > 0 || epochMismatch || wakeup is null)
        {
            return new RelayHostPollResponseDto(RelayEpochId, immediate);
        }

        TimeSpan timeout = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 30));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            _ = await wakeup.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Long-poll wait elapsed with no new items.
        }

        (List<RelayInboundItemDto> afterWait, _) = AcknowledgePrefixAndCollectBatch(0, null, collectWakeupIfEmpty: false);
        return new RelayHostPollResponseDto(RelayEpochId, afterWait);
    }

    private (List<RelayInboundItemDto> Batch, TaskCompletionSource<bool>? Wakeup) AcknowledgePrefixAndCollectBatch(
        long ackRelaySeq,
        string? epoch,
        bool collectWakeupIfEmpty)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateLock)
        {
            PruneExpiredLocked(nowUtc);
            if (ackRelaySeq > 0 && string.Equals(epoch, RelayEpochId, StringComparison.Ordinal))
            {
                DeleteAckedPrefixLocked(ackRelaySeq);
            }

            List<RelayInboundItemDto> batch = _inboundQueue.Values
                .Take(64)
                .Select(static e => e.Item)
                .ToList();

            if (batch.Count > 0 || !collectWakeupIfEmpty)
            {
                return (batch, null);
            }

            if (_hostWakeup.Task.IsCompleted)
            {
                _hostWakeup = CreateWakeupSource();
            }

            return (batch, _hostWakeup);
        }
    }

    private void DeleteAckedPrefixLocked(long ackRelaySeq)
    {
        List<long> toRemove = [];
        foreach (long seq in _inboundQueue.Keys)
        {
            if (seq > ackRelaySeq)
            {
                break;
            }

            toRemove.Add(seq);
        }

        foreach (long seq in toRemove)
        {
            if (!_inboundQueue.Remove(seq, out QueuedRelayEnvelope? removed))
            {
                continue;
            }

            ReleaseBytes(removed.ByteSize);
            if (_mailboxes.TryGetValue(removed.Item.MailboxId, out MailboxEntry? mb))
            {
                if (string.Equals(removed.Item.Kind, "event", StringComparison.Ordinal) && mb.UnackedEventCount > 0)
                {
                    mb.UnackedEventCount--;
                }
                else if (string.Equals(removed.Item.Kind, "open", StringComparison.Ordinal) && mb.UnackedOpenCount > 0)
                {
                    mb.UnackedOpenCount--;
                }
            }
        }
    }

    private static bool IsValidMailboxId(string? mailboxId) =>
        !string.IsNullOrWhiteSpace(mailboxId)
        && mailboxId.Length is >= 20 and <= 32
        && mailboxId.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static long EstimateJsonByteCount<TValue>(TValue value) =>
        Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(value)) + 64L;
}
