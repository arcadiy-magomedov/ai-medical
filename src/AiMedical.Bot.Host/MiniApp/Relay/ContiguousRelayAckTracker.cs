namespace AiMedical.Bot.Host.MiniApp.Relay;

/// <summary>
/// Tracks the highest contiguous <c>relaySeq</c> prefix whose items have all durably completed on <c>Bot.Host</c>,
/// guaranteeing that a failed or stalled earlier item is never skipped by later completions (<c>SPEC-13</c> Section 7.2, <c>F8</c>, <c>F20</c>).
/// </summary>
internal sealed class ContiguousRelayAckTracker
{
    private readonly Lock _lock = new();
    private readonly SortedSet<long> _completedAbovePrefix = [];
    private string? _knownEpoch;
    private long _contiguousAckSeq;

    /// <summary>
    /// Gets the currently tracked relay epoch identifier, if any.
    /// </summary>
    public string? KnownEpoch
    {
        get
        {
            lock (_lock)
            {
                return _knownEpoch;
            }
        }
    }

    /// <summary>
    /// Gets the highest contiguous <c>relaySeq</c> (<c>&gt;= 0</c>) safe to acknowledge and delete on the relay.
    /// </summary>
    public long ContiguousAckSeq
    {
        get
        {
            lock (_lock)
            {
                return _contiguousAckSeq;
            }
        }
    }

    /// <summary>
    /// Synchronizes the tracker with the relay's reported <paramref name="relayEpoch"/>.
    /// Resets the contiguous prefix to <c>0</c> whenever the relay epoch changes (for example, after a stateless container restart; <c>F10</c>).
    /// </summary>
    /// <param name="relayEpoch">Non-empty epoch ID returned by the relay.</param>
    /// <returns><see langword="true"/> when the epoch changed and active mailboxes must be re-registered; otherwise <see langword="false"/>.</returns>
    public bool SyncEpoch(string relayEpoch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relayEpoch);
        lock (_lock)
        {
            if (string.Equals(_knownEpoch, relayEpoch, StringComparison.Ordinal))
            {
                return false;
            }

            _knownEpoch = relayEpoch;
            _contiguousAckSeq = 0;
            _completedAbovePrefix.Clear();
            return true;
        }
    }

    /// <summary>
    /// Marks a single <paramref name="relaySeq"/> as durably handled and advances <see cref="ContiguousAckSeq"/>
    /// strictly across contiguous completed items.
    /// </summary>
    /// <param name="relaySeq">Positive per-epoch relay sequence number.</param>
    public void MarkCompleted(long relaySeq)
    {
        if (relaySeq <= 0)
        {
            return;
        }

        lock (_lock)
        {
            if (relaySeq <= _contiguousAckSeq)
            {
                return;
            }

            _ = _completedAbovePrefix.Add(relaySeq);
            while (_completedAbovePrefix.Remove(_contiguousAckSeq + 1))
            {
                _contiguousAckSeq++;
            }
        }
    }
}
