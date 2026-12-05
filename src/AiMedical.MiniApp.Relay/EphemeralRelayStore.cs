using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using AiMedical.Domain.Ui;

namespace AiMedical.MiniApp.Relay;

/// <summary>
/// Thread-safe, zero-persistence, memory-bounded ciphertext mailbox store implementing <c>E2EE-UI-v2</c>
/// (<c>SPEC-13</c> Sections 2 &amp; 7, <c>F2</c>, <c>F8</c>, <c>F10</c>, <c>F17</c>, <c>F20</c>).
/// Holds zero encryption keys, zero bot tokens, zero user/patient IDs, and zero PHI prior to Phase 2 host verification.
/// </summary>
internal sealed partial class EphemeralRelayStore
{
    private const long MailboxBaseOverheadBytes = 256;

    private readonly RelayServerOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly byte[] _hostTokenSha256;
    private readonly Lock _stateLock = new();
    private readonly Dictionary<string, MailboxEntry> _mailboxes = new(StringComparer.Ordinal);
    private readonly SortedDictionary<long, QueuedRelayEnvelope> _inboundQueue = [];
    private TaskCompletionSource<bool> _hostWakeup = CreateWakeupSource();
    private long _nextRelaySeq;
    private long _totalMemoryBytes;

    /// <summary>
    /// Initializes a new instance of the <see cref="EphemeralRelayStore"/> class.
    /// </summary>
    public EphemeralRelayStore(RelayServerOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.HostPublishToken) || options.HostPublishToken.Trim().Length < 24)
        {
            throw new ArgumentException("HostPublishToken must be at least 24 characters.", nameof(options));
        }

        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _hostTokenSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(options.HostPublishToken.Trim()));

        Span<byte> epochBytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(epochBytes);
        RelayEpochId = Base64Url.EncodeToString(epochBytes);
    }

    /// <summary>
    /// Gets the random 128-bit identifier for this in-memory relay epoch (<c>F10</c>).
    /// </summary>
    public string RelayEpochId { get; }

    /// <summary>
    /// Gets the current atomic global memory byte footprint across all mailboxes and buffers (<c>F17</c>).
    /// </summary>
    public long CurrentTotalMemoryBytes => Interlocked.Read(ref _totalMemoryBytes);

    /// <summary>
    /// Gets the current active mailbox count.
    /// </summary>
    public int ActiveMailboxCount
    {
        get
        {
            lock (_stateLock)
            {
                return _mailboxes.Count;
            }
        }
    }

    /// <summary>
    /// Verifies the <c>Authorization: Bearer &lt;HostPublishToken&gt;</c> header in constant time.
    /// </summary>
    public bool VerifyHostAuthorizationHeader(string? authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(authorizationHeader)
            || !authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string candidate = authorizationHeader["Bearer ".Length..].Trim();
        if (candidate.Length == 0)
        {
            return false;
        }

        byte[] candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(candidateHash, _hostTokenSha256);
    }

    private bool TryReserveBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return true;
        }

        while (true)
        {
            long current = Interlocked.Read(ref _totalMemoryBytes);
            long proposed = current + bytes;
            if (proposed > _options.MaxTotalMemoryBytes)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _totalMemoryBytes, proposed, current) == current)
            {
                return true;
            }
        }
    }

    private void ReleaseBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return;
        }

        long updated = Interlocked.Add(ref _totalMemoryBytes, -bytes);
        if (updated < 0)
        {
            Interlocked.Exchange(ref _totalMemoryBytes, 0);
        }
    }

    private static bool VerifyClientCapConstantTime(string? clientCapHeader, byte[] expectedCapSha256)
    {
        if (string.IsNullOrWhiteSpace(clientCapHeader))
        {
            return false;
        }

        try
        {
            byte[] rawCap = Base64Url.DecodeFromChars(clientCapHeader.Trim());
            if (rawCap.Length != 32)
            {
                return false;
            }

            byte[] actualSha = SHA256.HashData(rawCap);
            return CryptographicOperations.FixedTimeEquals(actualSha, expectedCapSha256);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryParseSha256Hex(string? hex, out byte[]? digest)
    {
        digest = null;
        if (string.IsNullOrWhiteSpace(hex) || hex.Trim().Length != 64)
        {
            return false;
        }

        try
        {
            digest = Convert.FromHexString(hex.Trim());
            return digest.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private void PruneExpiredLocked(DateTimeOffset nowUtc)
    {
        List<string>? expiredIds = null;
        foreach ((string id, MailboxEntry entry) in _mailboxes)
        {
            if (nowUtc >= entry.ExpiresAtUtc)
            {
                expiredIds ??= [];
                expiredIds.Add(id);
            }
            else
            {
                PruneExpiredSurfaceSlotsLocked(entry, nowUtc);
            }
        }

        if (expiredIds is null)
        {
            return;
        }

        foreach (string id in expiredIds)
        {
            RemoveMailboxLocked(id);
        }
    }

    private void PruneExpiredSurfaceSlotsLocked(MailboxEntry mailbox, DateTimeOffset nowUtc)
    {
        for (int i = mailbox.SurfaceSlotOrder.Count - 1; i >= 0; i--)
        {
            string nonce = mailbox.SurfaceSlotOrder[i];
            if (mailbox.SurfaceSlots.TryGetValue(nonce, out SurfaceSlotEntry? slot) && nowUtc >= slot.ExpiresAtUtc)
            {
                mailbox.SurfaceSlotOrder.RemoveAt(i);
                _ = mailbox.SurfaceSlots.Remove(nonce);
                ReleaseBytes(slot.ByteSize);
            }
        }
    }

    private bool RemoveMailboxLocked(string mailboxId)
    {
        if (!_mailboxes.Remove(mailboxId, out MailboxEntry? removed))
        {
            return false;
        }

        foreach (SurfaceSlotEntry slot in removed.SurfaceSlots.Values)
        {
            ReleaseBytes(slot.ByteSize);
        }

        foreach (TaskCompletionSource<bool> waiter in removed.SurfaceWaiters.Values)
        {
            _ = waiter.TrySetResult(true);
        }

        List<long> orphanSeqs = _inboundQueue
            .Where(kv => string.Equals(kv.Value.Item.MailboxId, mailboxId, StringComparison.Ordinal))
            .Select(static kv => kv.Key)
            .ToList();
        foreach (long seq in orphanSeqs)
        {
            if (_inboundQueue.Remove(seq, out QueuedRelayEnvelope? q))
            {
                ReleaseBytes(q.ByteSize);
            }
        }

        ReleaseBytes(removed.ReservedOverheadBytes);
        return true;
    }

    private static TaskCompletionSource<bool> CreateWakeupSource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void SignalHostWakeupLocked()
    {
        TaskCompletionSource<bool> prev = _hostWakeup;
        if (prev.Task.IsCompleted)
        {
            return;
        }

        _ = prev.TrySetResult(true);
    }

    private sealed class MailboxEntry(byte[] clientCapSha256, DateTimeOffset expiresAtUtc, long reservedOverheadBytes)
    {
        public byte[] ClientCapSha256 { get; set; } = clientCapSha256;

        public DateTimeOffset ExpiresAtUtc { get; set; } = expiresAtUtc;

        public long ReservedOverheadBytes { get; } = reservedOverheadBytes;

        public int UnackedEventCount { get; set; }

        public int UnackedOpenCount { get; set; }

        public RelayMailboxReceiptDto LatestReceipt { get; set; } = new(0, "active", "ok", 1);

        public Dictionary<string, SurfaceSlotEntry> SurfaceSlots { get; } = new(StringComparer.Ordinal);

        public List<string> SurfaceSlotOrder { get; } = [];

        public ConcurrentDictionary<string, TaskCompletionSource<bool>> SurfaceWaiters { get; } = new(StringComparer.Ordinal);
    }

    private sealed record SurfaceSlotEntry(
        bool Authorized,
        SurfaceFrameDto? Frame,
        DateTimeOffset ExpiresAtUtc,
        long ByteSize);

    private sealed record QueuedRelayEnvelope(
        RelayInboundItemDto Item,
        long ByteSize);
}
