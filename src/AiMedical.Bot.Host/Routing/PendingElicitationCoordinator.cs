using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using AiMedical.Bot.Host.Transport;
using AiMedical.Harness.Abstractions;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Implements the Stage 3 non-deadlocking elicitation fast-path (<c>specs/04</c> Section 3.3 &amp; Section 6),
/// bridging mid-turn <see cref="IElicitationBridge"/> clarification prompts to Telegram inline buttons and text replies
/// without contending on the outer per-chat <see cref="KeyedChatTurnGate"/>.
/// </summary>
internal sealed class PendingElicitationCoordinator
{
    private static readonly TimeSpan _elicitationTimeout = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<(long ChatId, int ThreadId), ActiveElicitationEntry> _byThread = new();
    private readonly ConcurrentDictionary<string, ActiveElicitationEntry> _byToken = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;

    public PendingElicitationCoordinator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    public IElicitationBridge CreateScopedBridge(
        ITelegramBotTransport transport,
        long chatId,
        int messageThreadId,
        long expectedSenderUserId,
        string patientHeaderLine) =>
        new ScopedTelegramElicitationBridge(
            this,
            transport,
            chatId,
            messageThreadId,
            expectedSenderUserId,
            patientHeaderLine);

    public async Task<bool> TryResolveFastPathAsync(
        BotInboundUpdate update,
        ITelegramBotTransport transport,
        CancellationToken ct)
    {
        if (update.SenderUserId is not long senderId)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(update.CallbackData)
            && update.CallbackData.StartsWith("eli:", StringComparison.Ordinal))
        {
            return await TryResolveCallbackAsync(update, senderId, transport, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(update.Text)
            && _byThread.TryGetValue((update.ChatId, update.MessageThreadId), out ActiveElicitationEntry? pending))
        {
            if (pending.ExpiresAtUtc <= _timeProvider.GetUtcNow())
            {
                RemoveEntry(pending);
                return false;
            }

            if (pending.ExpectedSenderUserId != senderId)
            {
                return false;
            }

            string trimmed = update.Text.Trim();
            if (IsCancelCommand(trimmed))
            {
                RemoveEntry(pending);
                pending.Completion.TrySetResult(new ElicitationResponseDto(false, null, DeclinedOrCancelled: true));
                return true;
            }

            string? matchedChoice = pending.Prompt.SuggestedChoices.FirstOrDefault(
                choice => string.Equals(choice.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
            if (matchedChoice is not null)
            {
                RemoveEntry(pending);
                pending.Completion.TrySetResult(new ElicitationResponseDto(true, matchedChoice, DeclinedOrCancelled: false));
                return true;
            }

            if (pending.Prompt.AllowFreeform || pending.Prompt.SuggestedChoices.Count == 0)
            {
                RemoveEntry(pending);
                pending.Completion.TrySetResult(new ElicitationResponseDto(true, trimmed, DeclinedOrCancelled: false));
                return true;
            }
        }

        return false;
    }

    public bool CancelForThread(long chatId, int messageThreadId)
    {
        if (!_byThread.TryRemove((chatId, messageThreadId), out ActiveElicitationEntry? entry))
        {
            return false;
        }

        _ = _byToken.TryRemove(KeyValuePair.Create(entry.Token8, entry));
        entry.Completion.TrySetResult(new ElicitationResponseDto(false, null, DeclinedOrCancelled: true));
        return true;
    }

    public void CancelAll()
    {
        foreach (ActiveElicitationEntry entry in _byThread.ToArray().Where(pair => _byThread.TryRemove(pair)).Select(static pair => pair.Value))
        {
            _ = _byToken.TryRemove(KeyValuePair.Create(entry.Token8, entry));
            entry.Completion.TrySetResult(new ElicitationResponseDto(false, null, DeclinedOrCancelled: true));
        }
    }

    private static bool IsCancelCommand(string text) =>
        string.Equals(text, "/cancel", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("/cancel@", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> TryResolveCallbackAsync(
        BotInboundUpdate update,
        long senderId,
        ITelegramBotTransport transport,
        CancellationToken ct)
    {
        string[] parts = update.CallbackData!.Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || !_byToken.TryGetValue(parts[1], out ActiveElicitationEntry? entry))
        {
            await AcknowledgeCallbackIfPresentAsync(update.CallbackQueryId, text: null, transport, ct).ConfigureAwait(false);
            return true;
        }

        if (entry.ExpiresAtUtc <= _timeProvider.GetUtcNow())
        {
            RemoveEntry(entry);
            await AcknowledgeCallbackIfPresentAsync(update.CallbackQueryId, text: null, transport, ct).ConfigureAwait(false);
            return true;
        }

        if (entry.ChatId != update.ChatId
            || entry.MessageThreadId != update.MessageThreadId
            || entry.ExpectedSenderUserId != senderId)
        {
            await AcknowledgeCallbackIfPresentAsync(update.CallbackQueryId, text: null, transport, ct).ConfigureAwait(false);
            return true;
        }

        RemoveEntry(entry);
        string action = parts[2];

        if (string.Equals(action, "cancel", StringComparison.Ordinal))
        {
            await AcknowledgeCallbackIfPresentAsync(update.CallbackQueryId, text: null, transport, ct).ConfigureAwait(false);
            entry.Completion.TrySetResult(new ElicitationResponseDto(false, null, DeclinedOrCancelled: true));
            return true;
        }

        if (int.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out int choiceIndex)
            && choiceIndex >= 0
            && choiceIndex < entry.Prompt.SuggestedChoices.Count)
        {
            string selected = entry.Prompt.SuggestedChoices[choiceIndex];
            await AcknowledgeCallbackIfPresentAsync(update.CallbackQueryId, selected, transport, ct).ConfigureAwait(false);

            if (update.MessageId is int messageId)
            {
                await transport.EditMessageTextAsync(
                    entry.ChatId,
                    messageId,
                    $"{entry.HeaderLine}\n{entry.Prompt.QuestionLocalized}\nSelected: {selected}",
                    inlineKeyboard: null,
                    ct: ct).ConfigureAwait(false);
            }

            entry.Completion.TrySetResult(new ElicitationResponseDto(true, selected, DeclinedOrCancelled: false));
            return true;
        }

        await AcknowledgeCallbackIfPresentAsync(update.CallbackQueryId, text: null, transport, ct).ConfigureAwait(false);
        return true;
    }

    private static Task AcknowledgeCallbackIfPresentAsync(
        string? callbackQueryId,
        string? text,
        ITelegramBotTransport transport,
        CancellationToken ct) =>
        string.IsNullOrWhiteSpace(callbackQueryId)
            ? Task.CompletedTask
            : transport.AnswerCallbackQueryAsync(callbackQueryId, text, ct: ct);

    private async Task<ElicitationResponseDto?> SendAndAwaitAsync(
        ITelegramBotTransport transport,
        long chatId,
        int messageThreadId,
        long expectedSenderUserId,
        string headerLine,
        ElicitationPromptDto prompt,
        CancellationToken ct)
    {
        string token8 = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        TaskCompletionSource<ElicitationResponseDto> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DateTimeOffset expiresAt = _timeProvider.GetUtcNow().Add(_elicitationTimeout);

        var entry = new ActiveElicitationEntry(
            Token8: token8,
            ChatId: chatId,
            MessageThreadId: messageThreadId,
            ExpectedSenderUserId: expectedSenderUserId,
            HeaderLine: headerLine,
            Prompt: prompt,
            ExpiresAtUtc: expiresAt,
            Completion: tcs);

        if (_byThread.TryRemove((chatId, messageThreadId), out ActiveElicitationEntry? displaced))
        {
            _byToken.TryRemove(displaced.Token8, out _);
            displaced.Completion.TrySetResult(new ElicitationResponseDto(false, null, DeclinedOrCancelled: true));
        }

        _byThread[(chatId, messageThreadId)] = entry;
        _byToken[token8] = entry;

        try
        {
            List<IReadOnlyList<BotInlineButton>> rows = BuildKeyboardRows(token8, prompt);
            string body = string.IsNullOrWhiteSpace(headerLine)
                ? prompt.QuestionLocalized
                : $"{headerLine}\n{prompt.QuestionLocalized}";

            _ = await transport.SendTextMessageAsync(
                chatId: chatId,
                messageThreadId: messageThreadId,
                text: body,
                inlineKeyboard: rows,
                forceReply: rows.Count == 0 && prompt.AllowFreeform,
                protectContent: true,
                ct: ct).ConfigureAwait(false);

            using CancellationTokenSource timeoutCts = new();
            using ITimer timeoutTimer = _timeProvider.CreateTimer(
                static state => ((CancellationTokenSource)state!).Cancel(),
                timeoutCts,
                _elicitationTimeout,
                Timeout.InfiniteTimeSpan);
            using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            return await tcs.Task.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ElicitationResponseDto(false, null, DeclinedOrCancelled: true);
        }
        finally
        {
            RemoveEntry(entry);
        }
    }

    private static List<IReadOnlyList<BotInlineButton>> BuildKeyboardRows(string token8, ElicitationPromptDto prompt)
    {
        List<IReadOnlyList<BotInlineButton>> rows = [];
        int maxButtons = Math.Min(prompt.SuggestedChoices.Count, 8);
        for (int i = 0; i < maxButtons; i++)
        {
            string label = prompt.SuggestedChoices[i];
            if (label.Length > 48)
            {
                label = $"{label[..45]}...";
            }

            rows.Add([new BotInlineButton(label, $"eli:{token8}:{i.ToString(CultureInfo.InvariantCulture)}")]);
        }

        string cancelLabel = BotLocalizedTextCatalog.CancelButton(prompt.TargetLocale);
        rows.Add([new BotInlineButton(cancelLabel, $"eli:{token8}:cancel")]);
        return rows;
    }

    private void RemoveEntry(ActiveElicitationEntry entry)
    {
        _ = _byThread.TryRemove(KeyValuePair.Create((entry.ChatId, entry.MessageThreadId), entry));
        _ = _byToken.TryRemove(KeyValuePair.Create(entry.Token8, entry));
    }

    private sealed record ActiveElicitationEntry(
        string Token8,
        long ChatId,
        int MessageThreadId,
        long ExpectedSenderUserId,
        string HeaderLine,
        ElicitationPromptDto Prompt,
        DateTimeOffset ExpiresAtUtc,
        TaskCompletionSource<ElicitationResponseDto> Completion);

    private sealed class ScopedTelegramElicitationBridge(
        PendingElicitationCoordinator coordinator,
        ITelegramBotTransport transport,
        long chatId,
        int messageThreadId,
        long expectedSenderUserId,
        string headerLine) : IElicitationBridge
    {
        public Task<ElicitationResponseDto?> RequestClarificationAsync(
            ElicitationPromptDto prompt,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(prompt);
            return coordinator.SendAndAwaitAsync(
                transport,
                chatId,
                messageThreadId,
                expectedSenderUserId,
                headerLine,
                prompt,
                ct);
        }
    }
}
