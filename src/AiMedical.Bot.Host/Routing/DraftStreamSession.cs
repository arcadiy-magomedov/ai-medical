using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Channels;
using AiMedical.Bot.Host.Transport;
using AiMedical.Harness.Abstractions;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Active Telegram streaming draft handle implementing <see cref="ITurnProgressSink"/> so orchestrators and tools
/// can stream animated live progress updates (<c>sendMessageDraft</c> / <c>sendRichMessageDraft</c>), periodic 12s
/// elapsed-time pulses during long synthesis stages, and native user Stop cancellation (<c>StoppedMessageGeneration</c>).
/// </summary>
internal sealed class DraftStreamSession : ITurnProgressSink, IAsyncDisposable
{
    internal static readonly TimeSpan RefreshPulseInterval = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan _minDraftInterval = TimeSpan.FromMilliseconds(400);

    private readonly ITelegramBotTransport _transport;
    private readonly long _chatId;
    private readonly int _messageThreadId;
    private readonly long _draftId;
    private readonly CancellationTokenSource _linkedCts;
    private readonly CancellationTokenSource _pulseCts;
    private readonly Task _pulseLoopTask;
    private readonly Channel<string> _stages = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        AllowSynchronousContinuations = true,
    });
    private Task _progressTask = Task.CompletedTask;
    private readonly TimeProvider _timeProvider;
    private readonly Action _onDispose;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private DateTimeOffset _lastSentAtUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _activeStageStartedAtUtc = DateTimeOffset.MinValue;
    private string? _activeStageText;
    private string? _lastSentStageText;
    private int _stoppedByUser;
    private int _disposed;

    public DraftStreamSession(
        ITelegramBotTransport transport,
        long chatId,
        int messageThreadId,
        long draftId,
        TimeProvider timeProvider,
        Action onDispose,
        CancellationToken parentToken = default)
    {
        _transport = transport;
        _chatId = chatId;
        _messageThreadId = messageThreadId;
        _draftId = draftId;
        _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        _pulseCts = CancellationTokenSource.CreateLinkedTokenSource(_linkedCts.Token);
        _timeProvider = timeProvider;
        _onDispose = onDispose;
        _pulseLoopTask = RunPeriodicPulseLoopAsync(_pulseCts.Token);
    }

    public long DraftId => _draftId;

    public CancellationToken TurnToken => _linkedCts.Token;

    public bool WasStoppedByUser => Volatile.Read(ref _stoppedByUser) == 1;

    public void MarkStoppedByUser()
    {
        if (Interlocked.Exchange(ref _stoppedByUser, 1) == 0 && Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                _linkedCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed as the turn completed.
            }
        }
    }

    /// <summary>
    /// Emits the initial empty draft so Telegram displays its native "Thinking..." animated placeholder with a Stop button.
    /// </summary>
    public void StartProgress() => _progressTask = RunProgressAsync(_pulseCts.Token);

    public void EndProgress()
    {
        _ = _stages.Writer.TryComplete();
        _pulseCts.Cancel();
    }

    private async Task RunProgressAsync(CancellationToken ct)
    {
        await _transport
            .SendMessageDraftAsync(_chatId, _draftId, _messageThreadId, string.Empty, canStop: true, keepOnStop: false, ct)
            .ConfigureAwait(false);
        await foreach (string stage in _stages.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            await SendStageAsync(stage, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public ValueTask ReportStageAsync(string stageText, CancellationToken ct = default)
    {
        if (!ct.IsCancellationRequested)
        {
            _ = _stages.Writer.TryWrite(stageText);
        }

        return ValueTask.CompletedTask;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Ephemeral streaming draft progress must never abort turn execution.")]
    private async ValueTask SendStageAsync(string stageText, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(stageText) || ct.IsCancellationRequested)
        {
            return;
        }

        string trimmed = stageText.Trim();
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            if (!string.Equals(_activeStageText, trimmed, StringComparison.Ordinal))
            {
                _activeStageText = trimmed;
                _activeStageStartedAtUtc = nowUtc;
            }

            if (string.Equals(_lastSentStageText, trimmed, StringComparison.Ordinal)
                || (_lastSentAtUtc != DateTimeOffset.MinValue && (nowUtc - _lastSentAtUtc) < _minDraftInterval))
            {
                return;
            }

            _lastSentStageText = trimmed;
            _lastSentAtUtc = nowUtc;
            await _transport
                .SendRichMessageDraftAsync(_chatId, _draftId, _messageThreadId, $"*{trimmed}*", canStop: true, keepOnStop: false, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected if user tapped Stop or host is shutting down.
        }
        catch
        {
            // Draft previews are strictly best-effort.
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <inheritdoc />
    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Awaits owned background draft refresh pulse task after signalling cancellation.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _onDispose();
        await _pulseCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_pulseLoopTask, _progressTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on session disposal.
        }
        finally
        {
            _pulseCts.Dispose();
            _linkedCts.Dispose();
            _sendLock.Dispose();
        }
    }

    private async Task RunPeriodicPulseLoopAsync(CancellationToken pulseToken)
    {
        try
        {
            while (!pulseToken.IsCancellationRequested)
            {
                await Task.Delay(RefreshPulseInterval, _timeProvider, pulseToken).ConfigureAwait(false);
                await TrySendElapsedPulseAsync(pulseToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when turn finishes or user cancels generation.
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Periodic draft keep-alive pulses are strictly best-effort.")]
    private async Task TrySendElapsedPulseAsync(CancellationToken pulseToken)
    {
        if (pulseToken.IsCancellationRequested)
        {
            return;
        }

        await _sendLock.WaitAsync(pulseToken).ConfigureAwait(false);
        try
        {
            if (pulseToken.IsCancellationRequested || string.IsNullOrWhiteSpace(_activeStageText))
            {
                return;
            }

            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            if (_activeStageStartedAtUtc == DateTimeOffset.MinValue
                || (nowUtc - _activeStageStartedAtUtc) < RefreshPulseInterval
                || (_lastSentAtUtc != DateTimeOffset.MinValue && (nowUtc - _lastSentAtUtc) < RefreshPulseInterval))
            {
                return;
            }

            int elapsedSeconds = Math.Max(12, (int)(nowUtc - _activeStageStartedAtUtc).TotalSeconds);
            string pulsedMarkdown = string.Create(CultureInfo.InvariantCulture, $"*{_activeStageText} ({elapsedSeconds}s)*");
            _lastSentAtUtc = nowUtc;
            await _transport
                .SendRichMessageDraftAsync(_chatId, _draftId, _messageThreadId, pulsedMarkdown, canStop: true, keepOnStop: false, pulseToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (pulseToken.IsCancellationRequested)
        {
            // Expected on cancellation.
        }
        catch
        {
            // Best-effort refresh pulse only.
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
