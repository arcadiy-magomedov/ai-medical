using System.Collections.Concurrent;
using AiMedical.Bot.Host.Transport;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Tracks active Telegram streaming drafts (<c>sendMessageDraft</c> / <c>sendRichMessageDraft</c>) per chat/thread
/// so inbound <c>StoppedMessageGeneration</c> updates immediately cancel the corresponding in-flight Copilot turn.
/// </summary>
internal sealed class DraftGenerationCoordinator : IDisposable
{
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<(long ChatId, int MessageThreadId, long DraftId), DraftStreamSession> _activeDrafts = new();
    private long _nextDraftId = 1;

    public DraftGenerationCoordinator(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<DraftStreamSession> StartDraftSessionAsync(
        ITelegramBotTransport transport,
        long chatId,
        int messageThreadId,
        CancellationToken parentToken)
    {
        ArgumentNullException.ThrowIfNull(transport);

        long draftId = Interlocked.Increment(ref _nextDraftId);
        (long ChatId, int MessageThreadId, long DraftId) key = (chatId, messageThreadId, draftId);
        DraftStreamSession session = new(
            transport,
            chatId,
            messageThreadId,
            draftId,
            _timeProvider,
            onDispose: () => _ = _activeDrafts.TryRemove(key, out _),
            parentToken: parentToken);

        _activeDrafts[key] = session;
        await session.StartThinkingPlaceholderAsync(session.TurnToken).ConfigureAwait(false);
        return session;
    }

    public bool TryStopGeneration(long chatId, int messageThreadId, long draftId)
    {
        if (_activeDrafts.TryGetValue((chatId, messageThreadId, draftId), out DraftStreamSession? session))
        {
            session.MarkStoppedByUser();
            return true;
        }

        // Also match by (chatId, draftId) if Telegram omits or normalizes thread ID on stop events.
        foreach (KeyValuePair<(long ChatId, int MessageThreadId, long DraftId), DraftStreamSession> kvp in _activeDrafts)
        {
            if (kvp.Key.ChatId == chatId && kvp.Key.DraftId == draftId)
            {
                kvp.Value.MarkStoppedByUser();
                return true;
            }
        }

        return false;
    }

    public void CancelAll()
    {
        foreach (DraftStreamSession session in _activeDrafts.Values)
        {
            session.MarkStoppedByUser();
        }
    }

    public void Dispose() => CancelAll();
}
