namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Provides reference-counted per-<c>ChatId</c> sequential turn execution via keyed <see cref="SemaphoreSlim"/> (<c>1, 1</c>) instances
/// so concurrent uploads, commands, and consultations within a private chat never race on SQLCipher or session state,
/// and active semaphores are never disposed while any waiter or holder is still queued or releasing.
/// </summary>
internal sealed class KeyedChatTurnGate : IDisposable
{
    private readonly Lock _sync = new();
    private readonly Dictionary<long, GateEntry> _entries = [];
    private bool _disposed;

    /// <summary>
    /// Gets the current number of chat keys with active holders or queued waiters.
    /// </summary>
    internal int ActiveChatCount
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Acquires the exclusive lock for <paramref name="chatId"/> asynchronously in FIFO order.
    /// </summary>
    /// <param name="chatId">Telegram chat ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An <see cref="IAsyncDisposable"/> lease that releases the per-chat semaphore when disposed.</returns>
    public async ValueTask<IAsyncDisposable> AcquireAsync(long chatId, CancellationToken ct)
    {
        GateEntry entry;
        Task waitTask;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();

            if (!_entries.TryGetValue(chatId, out GateEntry? existing))
            {
                existing = new GateEntry();
                _entries[chatId] = existing;
            }

            entry = existing;
            entry.ActiveCount++;
            waitTask = entry.Semaphore.WaitAsync(ct);
        }

        try
        {
            await waitTask.ConfigureAwait(false);
            return new Releaser(this, chatId, entry);
        }
        catch
        {
            ReleaseReferenceWithoutSemaphore(chatId, entry);
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        List<SemaphoreSlim>? idleSemaphores = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach ((long chatId, GateEntry entry) in _entries.ToArray())
            {
                if (entry.ActiveCount == 0)
                {
                    _ = _entries.Remove(chatId);
                    idleSemaphores ??= [];
                    idleSemaphores.Add(entry.Semaphore);
                }
            }
        }

        if (idleSemaphores is not null)
        {
            foreach (SemaphoreSlim semaphore in idleSemaphores)
            {
                semaphore.Dispose();
            }
        }
    }

    private void ReleaseHeldLease(long chatId, GateEntry entry)
    {
        bool shouldDispose = false;
        lock (_sync)
        {
            _ = entry.Semaphore.Release();
            entry.ActiveCount--;
            if (entry.ActiveCount == 0)
            {
                _ = _entries.Remove(chatId);
                shouldDispose = true;
            }
        }

        if (shouldDispose)
        {
            entry.Semaphore.Dispose();
        }
    }

    private void ReleaseReferenceWithoutSemaphore(long chatId, GateEntry entry)
    {
        bool shouldDispose = false;
        lock (_sync)
        {
            entry.ActiveCount--;
            if (entry.ActiveCount == 0)
            {
                _ = _entries.Remove(chatId);
                shouldDispose = true;
            }
        }

        if (shouldDispose)
        {
            entry.Semaphore.Dispose();
        }
    }

    private sealed class GateEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int ActiveCount { get; set; }
    }

    private sealed class Releaser(KeyedChatTurnGate owner, long chatId, GateEntry entry) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner.ReleaseHeldLease(chatId, entry);
            }

            return ValueTask.CompletedTask;
        }
    }
}
