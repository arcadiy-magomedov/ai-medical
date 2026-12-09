using System.Diagnostics.CodeAnalysis;
using AiMedical.Bot.Host.Observability;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Production <see cref="ITelegramBotTransport"/> adapter wrapping <see cref="ITelegramBotClient"/> (<c>Telegram.Bot</c> <c>22.10.5</c>)
/// with strict secret redaction on all transport errors and zero-temp-file in-memory stream handling.
/// </summary>
internal sealed class TelegramBotClientAdapter : ITelegramBotTransport
{
    private static readonly UpdateType[] _allowedUpdateTypes =
    [
        UpdateType.Message,
        UpdateType.CallbackQuery,
        UpdateType.ManagedBot,
        UpdateType.StoppedMessageGeneration,
    ];

    private readonly ITelegramBotClient _botClient;
    private readonly BotSecretRedactor _redactor;

    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramBotClientAdapter"/> class.
    /// </summary>
    /// <param name="botClient">Underlying <see cref="ITelegramBotClient"/> instance.</param>
    /// <param name="redactor">Optional secret redactor.</param>
    public TelegramBotClientAdapter(ITelegramBotClient botClient, BotSecretRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(botClient);
        _botClient = botClient;
        _redactor = redactor ?? new BotSecretRedactor();
    }

    /// <inheritdoc />
    public Task<BotIdentityDto> GetMeAsync(CancellationToken ct = default) =>
        ExecuteRedactedAsync(
            async token =>
            {
                BotFullInfo me = await _botClient.GetMe(token).ConfigureAwait(false);
                return new BotIdentityDto(
                    BotId: me.Id,
                    Username: me.Username ?? string.Empty,
                    HasTopicsEnabled: me.HasTopicsEnabled,
                    CanManageBots: me.CanManageBots);
            },
            ct);

    /// <inheritdoc />
    public Task<BotWebhookStatusDto> GetWebhookStatusAsync(CancellationToken ct = default) =>
        ExecuteRedactedAsync(
            async token =>
            {
                WebhookInfo info = await _botClient.GetWebhookInfo(token).ConfigureAwait(false);
                return new BotWebhookStatusDto(info.Url, info.PendingUpdateCount);
            },
            ct);

    /// <inheritdoc />
    public Task DeleteWebhookAsync(bool dropPendingUpdates, CancellationToken ct = default) =>
        ExecuteRedactedAsync(
            async token =>
            {
                await _botClient.DeleteWebhook(dropPendingUpdates, token).ConfigureAwait(false);
                return true;
            },
            ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<BotInboundUpdate>> GetUpdatesAsync(
        int? offset,
        int limit,
        int timeoutSeconds,
        CancellationToken ct = default) =>
        ExecuteRedactedAsync<IReadOnlyList<BotInboundUpdate>>(
            async token =>
            {
                Update[] rawUpdates = await _botClient.GetUpdates(
                    offset: offset,
                    limit: limit,
                    timeout: timeoutSeconds,
                    allowedUpdates: _allowedUpdateTypes,
                    cancellationToken: token).ConfigureAwait(false);

                List<BotInboundUpdate> mapped = new(rawUpdates.Length);
                foreach (Update raw in rawUpdates)
                {
                    BotInboundUpdate? converted = MapUpdate(raw);
                    if (converted is not null)
                    {
                        mapped.Add(converted);
                    }
                }

                return mapped;
            },
            ct);

    /// <inheritdoc />
    public Task<int> SendTextMessageAsync(
        long chatId,
        int messageThreadId,
        string text,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        bool forceReply = false,
        bool protectContent = true,
        CancellationToken ct = default) =>
        SendTextWithMarkupCoreAsync(
            chatId,
            messageThreadId,
            text,
            BuildReplyMarkup(inlineKeyboard, forceReply, webAppReplyButton: null, removeReplyKeyboard: false),
            protectContent,
            ct);

    /// <inheritdoc />
    public Task<int> SendTextMessageAsync(
        long chatId,
        int messageThreadId,
        string text,
        BotWebAppKeyboardButton? webAppReplyButton,
        bool removeReplyKeyboard = false,
        bool protectContent = true,
        CancellationToken ct = default) =>
        SendTextWithMarkupCoreAsync(
            chatId,
            messageThreadId,
            text,
            BuildReplyMarkup(inlineKeyboard: null, forceReply: false, webAppReplyButton, removeReplyKeyboard),
            protectContent,
            ct);

    private Task<int> SendTextWithMarkupCoreAsync(
        long chatId,
        int messageThreadId,
        string text,
        ReplyMarkup? markup,
        bool protectContent,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        int? threadArg = NormalizeThreadArgument(messageThreadId);

        return ExecuteRedactedAsync(
            async token =>
            {
                Message sent = await _botClient.SendMessage(
                    chatId: new ChatId(chatId),
                    text: text,
                    replyMarkup: markup,
                    messageThreadId: threadArg,
                    protectContent: protectContent,
                    cancellationToken: token).ConfigureAwait(false);
                return sent.MessageId;
            },
            ct);
    }

    /// <inheritdoc />
    public Task EditMessageTextAsync(
        long chatId,
        int messageId,
        string text,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        InlineKeyboardMarkup? markup = BuildInlineKeyboard(inlineKeyboard);

        return ExecuteRedactedAsync(
            async token =>
            {
                _ = await _botClient.EditMessageText(
                    chatId: new ChatId(chatId),
                    messageId: messageId,
                    text: text,
                    replyMarkup: markup,
                    cancellationToken: token).ConfigureAwait(false);
                return true;
            },
            ct);
    }

    /// <inheritdoc />
    public Task AnswerCallbackQueryAsync(
        string callbackQueryId,
        string? text = null,
        bool showAlert = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callbackQueryId);

        return ExecuteRedactedAsync(
            async token =>
            {
                await _botClient.AnswerCallbackQuery(
                    callbackQueryId: callbackQueryId,
                    text: text,
                    showAlert: showAlert,
                    cancellationToken: token).ConfigureAwait(false);
                return true;
            },
            ct);
    }

    /// <inheritdoc />
    public Task<int> CreateForumTopicAsync(
        long chatId,
        string topicTitle,
        CancellationToken ct = default) =>
        CreateForumTopicAsync(chatId, topicTitle, iconColor: null, ct);

    /// <inheritdoc />
    public Task<int> CreateForumTopicAsync(
        long chatId,
        string topicTitle,
        int? iconColor,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topicTitle);

        return ExecuteRedactedAsync(
            async token =>
            {
                ForumTopic topic = await _botClient.CreateForumTopic(
                    chatId: new ChatId(chatId),
                    name: topicTitle.Trim(),
                    iconColor: iconColor,
                    cancellationToken: token).ConfigureAwait(false);
                return topic.MessageThreadId;
            },
            ct);
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Falls back cleanly to standard SendMessage if rich formatting is rejected by a client or API constraint.")]
    public Task<int> SendRichMessageAsync(
        long chatId,
        int messageThreadId,
        string richMarkdown,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        bool protectContent = true,
        CancellationToken ct = default) =>
        SendRichWithMarkupCoreAsync(
            chatId,
            messageThreadId,
            richMarkdown,
            BuildInlineKeyboard(inlineKeyboard),
            protectContent,
            ct);

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Falls back cleanly to standard SendMessage if rich formatting is rejected by a client or API constraint.")]
    public Task<int> SendRichMessageAsync(
        long chatId,
        int messageThreadId,
        string richMarkdown,
        BotWebAppKeyboardButton? webAppReplyButton,
        bool removeReplyKeyboard = false,
        bool protectContent = true,
        CancellationToken ct = default) =>
        SendRichWithMarkupCoreAsync(
            chatId,
            messageThreadId,
            richMarkdown,
            BuildReplyMarkup(inlineKeyboard: null, forceReply: false, webAppReplyButton, removeReplyKeyboard),
            protectContent,
            ct);

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Falls back cleanly to standard SendMessage if rich formatting is rejected by a client or API constraint.")]
    private async Task<int> SendRichWithMarkupCoreAsync(
        long chatId,
        int messageThreadId,
        string richMarkdown,
        ReplyMarkup? markup,
        bool protectContent,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(richMarkdown);
        int? threadArg = NormalizeThreadArgument(messageThreadId);

        try
        {
            return await ExecuteRedactedAsync(
                async token =>
                {
                    Message sent = await _botClient.SendRichMessage(
                        chatId: new ChatId(chatId),
                        richMessage: new InputRichMessage { Markdown = richMarkdown },
                        replyMarkup: markup,
                        messageThreadId: threadArg,
                        protectContent: protectContent,
                        cancellationToken: token).ConfigureAwait(false);
                    return sent.MessageId;
                },
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return await SendTextWithMarkupCoreAsync(
                chatId,
                messageThreadId,
                richMarkdown,
                markup,
                protectContent,
                ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort ephemeral streaming drafts must never abort final clinical or trainer delivery.")]
    public async Task SendMessageDraftAsync(
        long chatId,
        long draftId,
        int messageThreadId,
        string text,
        bool canStop = true,
        bool keepOnStop = false,
        CancellationToken ct = default)
    {
        if (draftId == 0)
        {
            return;
        }

        int? threadArg = NormalizeThreadArgument(messageThreadId);
        string safeText = text ?? string.Empty;
        if (safeText.Length > 4096)
        {
            safeText = safeText[..4096];
        }

        try
        {
            await _botClient.SendMessageDraft(
                chatId: chatId,
                draftId: draftId,
                text: safeText,
                messageThreadId: threadArg,
                canStop: canStop,
                keepOnStop: keepOnStop,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ephemeral draft delivery is best-effort.
        }
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort rich streaming drafts fall back to plain drafts without disrupting turn completion.")]
    public async Task SendRichMessageDraftAsync(
        long chatId,
        long draftId,
        int messageThreadId,
        string richMarkdown,
        bool canStop = true,
        bool keepOnStop = false,
        CancellationToken ct = default)
    {
        if (draftId == 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(richMarkdown))
        {
            await SendMessageDraftAsync(chatId, draftId, messageThreadId, string.Empty, canStop, keepOnStop, ct).ConfigureAwait(false);
            return;
        }

        int? threadArg = NormalizeThreadArgument(messageThreadId);
        try
        {
            await _botClient.SendRichMessageDraft(
                chatId: chatId,
                draftId: draftId,
                richMessage: new InputRichMessage { Markdown = richMarkdown },
                messageThreadId: threadArg,
                canStop: canStop,
                keepOnStop: keepOnStop,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            await SendMessageDraftAsync(chatId, draftId, messageThreadId, richMarkdown, canStop, keepOnStop, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort menu command registration must never prevent polling startup.")]
    public async Task SetMyCommandsAsync(
        IReadOnlyList<BotMenuCommand> commands,
        string? languageCode = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commands);
        BotCommand[] mapped = commands
            .Select(static c => new BotCommand { Command = c.Command, Description = c.Description })
            .ToArray();

        try
        {
            await _botClient.SetMyCommands(
                commands: mapped,
                languageCode: languageCode,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Menu command registration is best-effort.
        }
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort menu command removal must never prevent polling startup.")]
    public async Task DeleteMyCommandsAsync(string? languageCode = null, CancellationToken ct = default)
    {
        try
        {
            await _botClient.DeleteMyCommands(
                languageCode: languageCode,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Menu command removal is best-effort.
        }
    }

    /// <inheritdoc />
    public Task<string> GetManagedBotTokenAsync(
        long managedBotUserId,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(managedBotUserId, 0);

        return ExecuteRedactedAsync(
            async token =>
            {
                string managedToken = await _botClient.GetManagedBotToken(managedBotUserId, token).ConfigureAwait(false);
                _redactor.RegisterDynamicSecret(managedToken);
                return managedToken;
            },
            ct);
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort managed bot access lockdown logs/continues if API flags are not yet supported on an older bot configuration.")]
    public async Task SetManagedBotAccessSettingsAsync(
        long managedBotUserId,
        bool isAccessRestricted,
        IReadOnlyList<long>? addedUserIds = null,
        CancellationToken ct = default)
    {
        if (managedBotUserId <= 0)
        {
            return;
        }

        try
        {
            await _botClient.SetManagedBotAccessSettings(
                userId: managedBotUserId,
                isAccessRestricted: isAccessRestricted,
                addedUserIds: addedUserIds,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Owner-only access enforcement is also guaranteed fail-closed in BotUpdateDispatcher.
        }
    }

    /// <inheritdoc />
    public Task<int> SendPhotoPngAsync(
        ReadOnlyMemory<byte> pngBytes,
        long chatId,
        int messageThreadId,
        string fileName = "chart.png",
        string? caption = null,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        bool protectContent = true,
        CancellationToken ct = default)
    {
        if (pngBytes.IsEmpty)
        {
            throw new ArgumentException("PNG byte buffer must not be empty.", nameof(pngBytes));
        }

        string safeFileName = string.IsNullOrWhiteSpace(fileName) ? "chart.png" : fileName.Trim();
        ReplyMarkup? markup = BuildInlineKeyboard(inlineKeyboard);
        int? threadArg = NormalizeThreadArgument(messageThreadId);

        return ExecuteRedactedAsync(
            async token =>
            {
                using MemoryStream pngStream = new(pngBytes.ToArray(), writable: false);
                InputFileStream inputFile = InputFile.FromStream(pngStream, safeFileName);
                Message sent = await _botClient.SendPhoto(
                    chatId: new ChatId(chatId),
                    photo: inputFile,
                    caption: caption,
                    replyMarkup: markup,
                    messageThreadId: threadArg,
                    protectContent: protectContent,
                    cancellationToken: token).ConfigureAwait(false);
                return sent.MessageId;
            },
            ct);
    }

    /// <inheritdoc />
    public Task<byte[]> DownloadFileToMemoryAsync(
        string fileId,
        int maxBytes,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxBytes, 0);

        return ExecuteRedactedAsync(
            async token =>
            {
                TGFile tgFile = await _botClient.GetFile(fileId, token).ConfigureAwait(false);
                if (tgFile.FileSize is long reportedSize && reportedSize > maxBytes)
                {
                    throw new InvalidOperationException($"Telegram file exceeds maximum permitted size of {maxBytes} bytes.");
                }

                if (string.IsNullOrWhiteSpace(tgFile.FilePath))
                {
                    throw new InvalidOperationException("Telegram getFile response did not include a downloadable FilePath.");
                }

                using MemoryStream memory = new();
                await _botClient.DownloadFile(tgFile.FilePath, memory, token).ConfigureAwait(false);
                if (memory.Length > maxBytes)
                {
                    throw new InvalidOperationException($"Downloaded Telegram file exceeded maximum permitted size of {maxBytes} bytes.");
                }

                return memory.ToArray();
            },
            ct);
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort cloud retention cleanup must never fail an already persisted vault operation.")]
    public async Task DeleteMessageIfPossibleAsync(
        long chatId,
        int messageId,
        CancellationToken ct = default)
    {
        try
        {
            await _botClient.DeleteMessage(new ChatId(chatId), messageId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Intentionally ignored when message deletion is unavailable or already deleted.
        }
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort context header pinning must never abort onboarding or topic provisioning.")]
    public async Task PinChatMessageIfPossibleAsync(
        long chatId,
        int messageId,
        CancellationToken ct = default)
    {
        try
        {
            await _botClient.PinChatMessage(new ChatId(chatId), messageId, disableNotification: true, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Intentionally ignored when client/chat permissions disallow pinning.
        }
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort typing indicator must never abort an in-progress clinical or trainer turn.")]
    public async Task SendChatActionAsync(
        long chatId,
        int messageThreadId,
        CancellationToken ct = default)
    {
        int? threadArg = NormalizeThreadArgument(messageThreadId);
        try
        {
            await _botClient.SendChatAction(
                new ChatId(chatId),
                ChatAction.Typing,
                messageThreadId: threadArg,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Intentionally ignored so transient chat-action errors never disrupt message or vault delivery.
        }
    }

    /// <summary>
    /// Maps a <c>Telegram.Bot</c> <see cref="Update"/> into a transport-agnostic <see cref="BotInboundUpdate"/>,
    /// returning <see langword="null"/> for unsupported update kinds.
    /// </summary>
    /// <param name="update">Raw Telegram SDK update.</param>
    /// <returns>The mapped <see cref="BotInboundUpdate"/>, or <see langword="null"/>.</returns>
    public static BotInboundUpdate? MapUpdate(Update update)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.Message is Message message)
        {
            return MapMessageUpdate(update.Id, message);
        }

        if (update.CallbackQuery is CallbackQuery callback)
        {
            return MapCallbackUpdate(update.Id, callback);
        }

        if (update.ManagedBot is ManagedBotUpdated managedBot)
        {
            return MapManagedBotUpdate(update.Id, managedBot);
        }

        if (update.StoppedMessageGeneration is MessageGenerationStopped stopped)
        {
            return MapStoppedGenerationUpdate(update.Id, stopped);
        }

        return null;
    }

    private static BotInboundUpdate MapManagedBotUpdate(int updateId, ManagedBotUpdated managedBot) =>
        new(
            UpdateId: updateId,
            ChatId: managedBot.User.Id,
            IsPrivateChat: true,
            SenderUserId: managedBot.User.Id,
            MessageThreadId: 0,
            SenderLanguageCode: managedBot.User.LanguageCode,
            ManagedBotUpdate: new ManagedBotUpdatePayload(
                OwnerTelegramUserId: managedBot.User.Id,
                ManagedBotUserId: managedBot.Bot.Id,
                BotUsername: managedBot.Bot.Username ?? string.Empty,
                BotDisplayName: managedBot.Bot.FirstName));

    private static BotInboundUpdate MapStoppedGenerationUpdate(int updateId, MessageGenerationStopped stopped)
    {
        int normalizedThreadId = stopped.MessageThreadId is > 0 ? stopped.MessageThreadId.Value : 0;
        return new BotInboundUpdate(
            UpdateId: updateId,
            ChatId: stopped.Chat.Id,
            IsPrivateChat: stopped.Chat.Type == ChatType.Private,
            SenderUserId: stopped.Chat.Id,
            MessageThreadId: normalizedThreadId,
            StoppedGeneration: new StoppedGenerationUpdatePayload(
                ChatId: stopped.Chat.Id,
                MessageThreadId: normalizedThreadId,
                DraftId: stopped.DraftId));
    }

    private static BotInboundUpdate MapMessageUpdate(int updateId, Message message)
    {
        int normalizedThreadId = message.MessageThreadId is > 0 ? message.MessageThreadId.Value : 0;
        BotDocumentAttachment? attachment = ExtractAttachment(message);

        return new BotInboundUpdate(
            UpdateId: updateId,
            ChatId: message.Chat.Id,
            IsPrivateChat: message.Chat.Type == ChatType.Private,
            SenderUserId: message.From?.Id,
            MessageThreadId: normalizedThreadId,
            Text: message.Text ?? message.Caption,
            DocumentAttachment: attachment,
            CallbackQueryId: null,
            CallbackData: null,
            MessageId: message.MessageId,
            SenderLanguageCode: message.From?.LanguageCode,
            IsSenderBot: message.From?.IsBot ?? false,
            HasSenderChat: message.SenderChat is not null,
            WebAppDataJson: message.WebAppData?.Data,
            WebAppButtonText: message.WebAppData?.ButtonText);
    }

    private static BotInboundUpdate? MapCallbackUpdate(int updateId, CallbackQuery callback)
    {
        if (callback.Message is null)
        {
            return null;
        }

        int normalizedThreadId = callback.Message.MessageThreadId is > 0
            ? callback.Message.MessageThreadId.Value
            : 0;

        return new BotInboundUpdate(
            UpdateId: updateId,
            ChatId: callback.Message.Chat.Id,
            IsPrivateChat: callback.Message.Chat.Type == ChatType.Private,
            SenderUserId: callback.From.Id,
            MessageThreadId: normalizedThreadId,
            Text: null,
            DocumentAttachment: null,
            CallbackQueryId: callback.Id,
            CallbackData: callback.Data,
            MessageId: callback.Message.MessageId,
            SenderLanguageCode: callback.From.LanguageCode,
            IsSenderBot: callback.From.IsBot,
            HasSenderChat: false);
    }

    private static BotDocumentAttachment? ExtractAttachment(Message message)
    {
        if (message.Document is Document doc && !string.IsNullOrWhiteSpace(doc.FileId))
        {
            string fileName = string.IsNullOrWhiteSpace(doc.FileName) ? "document.pdf" : doc.FileName;
            string mimeType = string.IsNullOrWhiteSpace(doc.MimeType) ? "application/octet-stream" : doc.MimeType;
            return new BotDocumentAttachment(
                FileId: doc.FileId,
                FileName: fileName,
                MimeType: mimeType,
                FileSizeBytes: doc.FileSize,
                IsPhotoAttachment: false);
        }

        if (message.Photo is { Length: > 0 } photos)
        {
            PhotoSize largest = photos
                .OrderByDescending(static p => p.FileSize ?? ((long)p.Width * p.Height))
                .First();
            return new BotDocumentAttachment(
                FileId: largest.FileId,
                FileName: "photo.jpg",
                MimeType: "image/jpeg",
                FileSizeBytes: largest.FileSize,
                IsPhotoAttachment: true);
        }

        return null;
    }

    private static int? NormalizeThreadArgument(int messageThreadId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(messageThreadId);
        return messageThreadId == 0 ? null : messageThreadId;
    }

    private static ReplyMarkup? BuildReplyMarkup(
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard,
        bool forceReply,
        BotWebAppKeyboardButton? webAppReplyButton,
        bool removeReplyKeyboard)
    {
        InlineKeyboardMarkup? inline = BuildInlineKeyboard(inlineKeyboard);
        if (inline is not null)
        {
            return inline;
        }

        if (webAppReplyButton is not null)
        {
            KeyboardButton button = KeyboardButton.WithWebApp(
                webAppReplyButton.Text,
                new WebAppInfo { Url = webAppReplyButton.WebAppUrl });
            return new ReplyKeyboardMarkup(button)
            {
                ResizeKeyboard = true,
                OneTimeKeyboard = true,
            };
        }

        if (removeReplyKeyboard)
        {
            return new ReplyKeyboardRemove();
        }

        return forceReply ? new ForceReplyMarkup { Selective = true } : null;
    }

    private static InlineKeyboardMarkup? BuildInlineKeyboard(
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? rows)
    {
        if (rows is null || rows.Count == 0)
        {
            return null;
        }

        List<List<InlineKeyboardButton>> mappedRows = new(rows.Count);
        foreach (IReadOnlyList<BotInlineButton> row in rows)
        {
            if (row.Count == 0)
            {
                continue;
            }

            List<InlineKeyboardButton> buttonRow = new(row.Count);
            foreach (BotInlineButton button in row)
            {
                buttonRow.Add(button.IsUrlButton
                    ? InlineKeyboardButton.WithUrl(button.Text, button.Url!)
                    : InlineKeyboardButton.WithCallbackData(button.Text, button.CallbackData));
            }

            mappedRows.Add(buttonRow);
        }

        return mappedRows.Count == 0 ? null : new InlineKeyboardMarkup(mappedRows);
    }

    private async Task<T> ExecuteRedactedAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        try
        {
            return await action(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiRequestException ex)
        {
            bool isTransient = ex.ErrorCode is 429 or >= 500;
            throw new TelegramTransportException(
                _redactor.Redact(ex.Message),
                statusCode: ex.ErrorCode,
                retryAfterSeconds: ex.Parameters?.RetryAfter,
                isTransient: isTransient);
        }
        catch (HttpRequestException ex)
        {
            int? code = ex.StatusCode.HasValue ? (int)ex.StatusCode.Value : null;
            throw new TelegramTransportException(
                _redactor.RedactException(ex),
                statusCode: code,
                retryAfterSeconds: null,
                isTransient: code is null or 408 or 429 or >= 500);
        }
        catch (TaskCanceledException ex)
        {
            throw new TelegramTransportException(
                _redactor.RedactException(ex),
                statusCode: 408,
                retryAfterSeconds: null,
                isTransient: true);
        }
    }
}
