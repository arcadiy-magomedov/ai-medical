namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Transport port abstracting outbound HTTPS long-polling and Bot API 9.4 Forum Topic operations over <c>Telegram.Bot</c>
/// so every onboarding, routing, clinical, trainer, PDF mismatch, and in-memory PNG chart flow can be verified deterministically in memory.
/// </summary>
internal interface ITelegramBotTransport
{
    /// <summary>
    /// Queries <c>getMe</c> to verify bot credentials, username, and <c>HasTopicsEnabled</c>.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The verified <see cref="BotIdentityDto"/>.</returns>
    Task<BotIdentityDto> GetMeAsync(CancellationToken ct = default);

    /// <summary>
    /// Queries <c>getWebhookInfo</c> to confirm zero active webhook listeners.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The current <see cref="BotWebhookStatusDto"/>.</returns>
    Task<BotWebhookStatusDto> GetWebhookStatusAsync(CancellationToken ct = default);

    /// <summary>
    /// Clears any residual webhook registration so outbound <c>getUpdates</c> long-polling is unblocked.
    /// </summary>
    /// <param name="dropPendingUpdates">Whether to drop pending server updates.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task DeleteWebhookAsync(bool dropPendingUpdates, CancellationToken ct = default);

    /// <summary>
    /// Polls a batch of inbound updates via outbound HTTPS <c>getUpdates</c>.
    /// </summary>
    /// <param name="offset">Optional inclusive <c>update_id</c> offset.</param>
    /// <param name="limit">Maximum number of updates to return (<c>1..100</c>).</param>
    /// <param name="timeoutSeconds">Server-side long-polling timeout in seconds.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered list of mapped <see cref="BotInboundUpdate"/> records.</returns>
    Task<IReadOnlyList<BotInboundUpdate>> GetUpdatesAsync(
        int? offset,
        int limit,
        int timeoutSeconds,
        CancellationToken ct = default);

    /// <summary>
    /// Sends a localized text message into <paramref name="chatId"/> and <paramref name="messageThreadId"/> (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="messageThreadId">Target thread ID (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).</param>
    /// <param name="text">Localized message text.</param>
    /// <param name="inlineKeyboard">Optional rows of inline keyboard buttons.</param>
    /// <param name="forceReply">True to attach a selective <c>ForceReplyMarkup</c> when <paramref name="inlineKeyboard"/> is <see langword="null"/>.</param>
    /// <param name="protectContent">True to set Telegram <c>protect_content = true</c> on clinical/trainer messages.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The assigned Telegram <c>message_id</c>.</returns>
    Task<int> SendTextMessageAsync(
        long chatId,
        int messageThreadId,
        string text,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        bool forceReply = false,
        bool protectContent = true,
        CancellationToken ct = default);

    /// <summary>
    /// Sends a localized text message with an optional <c>KeyboardButton.WithWebApp</c> reply keyboard or <c>ReplyKeyboardRemove</c> (<c>SPEC-13</c>).
    /// </summary>
    Task<int> SendTextMessageAsync(
        long chatId,
        int messageThreadId,
        string text,
        BotWebAppKeyboardButton? webAppReplyButton,
        bool removeReplyKeyboard = false,
        bool protectContent = true,
        CancellationToken ct = default) =>
        SendTextMessageAsync(chatId, messageThreadId, text, inlineKeyboard: null, forceReply: false, protectContent, ct);

    /// <summary>
    /// Edits an existing bot message in place (for example, after an inline button selection or workout set update).
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="messageId">Target message ID to edit.</param>
    /// <param name="text">Updated localized message text.</param>
    /// <param name="inlineKeyboard">Optional updated inline keyboard rows.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous edit operation.</returns>
    Task EditMessageTextAsync(
        long chatId,
        int messageId,
        string text,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        CancellationToken ct = default);

    /// <summary>
    /// Acknowledges an inline button <c>CallbackQuery</c>.
    /// </summary>
    /// <param name="callbackQueryId">Telegram callback query ID.</param>
    /// <param name="text">Optional brief toast notification text.</param>
    /// <param name="showAlert">True to display a modal alert instead of a toast.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous acknowledgment.</returns>
    Task AnswerCallbackQueryAsync(
        string callbackQueryId,
        string? text = null,
        bool showAlert = false,
        CancellationToken ct = default);

    /// <summary>
    /// Provisions a dedicated Bot API 9.4 Private-Chat Forum Topic and returns its positive <c>message_thread_id</c>.
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="topicTitle">Localized Forum Topic title.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The newly created positive <c>message_thread_id</c> (<c>&gt; 0</c>).</returns>
    Task<int> CreateForumTopicAsync(
        long chatId,
        string topicTitle,
        CancellationToken ct = default);

    /// <summary>
    /// Provisions a dedicated Private-Chat Forum Topic with an optional RGB <paramref name="iconColor"/>.
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="topicTitle">Localized Forum Topic title.</param>
    /// <param name="iconColor">Optional Telegram Forum Topic RGB icon color.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The newly created positive <c>message_thread_id</c> (<c>&gt; 0</c>).</returns>
    Task<int> CreateForumTopicAsync(
        long chatId,
        string topicTitle,
        int? iconColor,
        CancellationToken ct = default) =>
        CreateForumTopicAsync(chatId, topicTitle, ct);

    /// <summary>
    /// Streams an in-memory PNG chart buffer directly to Telegram without writing any temporary image files to disk.
    /// </summary>
    /// <param name="pngBytes">In-memory PNG byte buffer.</param>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="messageThreadId">Target thread ID (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).</param>
    /// <param name="fileName">Logical attachment filename (for example, <c>chart.png</c>).</param>
    /// <param name="caption">Optional localized caption including clinical/trainer safety notice.</param>
    /// <param name="inlineKeyboard">Optional inline keyboard rows.</param>
    /// <param name="protectContent">True to set Telegram <c>protect_content = true</c>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The assigned Telegram <c>message_id</c>.</returns>
    Task<int> SendPhotoPngAsync(
        ReadOnlyMemory<byte> pngBytes,
        long chatId,
        int messageThreadId,
        string fileName = "chart.png",
        string? caption = null,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        bool protectContent = true,
        CancellationToken ct = default);

    /// <summary>
    /// Downloads an attachment directly into an in-memory byte array after enforcing <paramref name="maxBytes"/>,
    /// never writing unencrypted bytes to disk.
    /// </summary>
    /// <param name="fileId">Telegram <c>file_id</c>.</param>
    /// <param name="maxBytes">Maximum permitted byte size (for example, <c>20 MiB</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The downloaded file bytes in memory.</returns>
    Task<byte[]> DownloadFileToMemoryAsync(
        string fileId,
        int maxBytes,
        CancellationToken ct = default);

    /// <summary>
    /// Best-effort deletion of a sensitive user message (such as <c>/start &lt;token&gt;</c> or a raw uploaded PDF) to minimize cloud retention.
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="messageId">Target message ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the best-effort deletion.</returns>
    Task DeleteMessageIfPossibleAsync(
        long chatId,
        int messageId,
        CancellationToken ct = default);

    /// <summary>
    /// Best-effort pinning of a Topic context/safety banner message.
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="messageId">Target message ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the best-effort pin operation.</returns>
    Task PinChatMessageIfPossibleAsync(
        long chatId,
        int messageId,
        CancellationToken ct = default);

    /// <summary>
    /// Sends a transient chat action indicator (such as <c>typing</c>) to <paramref name="chatId"/> and <paramref name="messageThreadId"/>.
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="messageThreadId">Target thread ID (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the best-effort chat action operation.</returns>
    Task SendChatActionAsync(
        long chatId,
        int messageThreadId,
        CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Sends a structured Telegram Rich Message using Rich Markdown formatting, falling back to plain text if unsupported.
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="messageThreadId">Target thread ID (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).</param>
    /// <param name="richMarkdown">Rich Markdown payload (headings, tables, collapsible details blocks).</param>
    /// <param name="inlineKeyboard">Optional inline keyboard rows (callback or URL buttons).</param>
    /// <param name="protectContent">True to set Telegram <c>protect_content = true</c>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The assigned Telegram <c>message_id</c>.</returns>
    Task<int> SendRichMessageAsync(
        long chatId,
        int messageThreadId,
        string richMarkdown,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
        bool protectContent = true,
        CancellationToken ct = default) =>
        SendTextMessageAsync(chatId, messageThreadId, richMarkdown, inlineKeyboard, forceReply: false, protectContent, ct);

    /// <summary>
    /// Sends a structured Telegram Rich Message with an optional <c>KeyboardButton.WithWebApp</c> reply keyboard or <c>ReplyKeyboardRemove</c> (<c>SPEC-13</c>).
    /// </summary>
    Task<int> SendRichMessageAsync(
        long chatId,
        int messageThreadId,
        string richMarkdown,
        BotWebAppKeyboardButton? webAppReplyButton,
        bool removeReplyKeyboard = false,
        bool protectContent = true,
        CancellationToken ct = default) =>
        SendTextMessageAsync(chatId, messageThreadId, richMarkdown, webAppReplyButton, removeReplyKeyboard, protectContent, ct);

    /// <summary>
    /// Streams an ephemeral plain-text draft preview (<c>sendMessageDraft</c>). Passing an empty <paramref name="text"/>
    /// renders Telegram's native "Thinking..." animated placeholder.
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="draftId">Non-zero draft identifier animated smoothly across updates with the same ID.</param>
    /// <param name="messageThreadId">Target thread ID (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).</param>
    /// <param name="text">Draft text (<c>0..4096</c> chars; empty shows native Thinking placeholder).</param>
    /// <param name="canStop">True to show a native Stop button emitting <c>StoppedMessageGeneration</c>.</param>
    /// <param name="keepOnStop">True to keep the draft briefly visible when stopped.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the best-effort draft update.</returns>
    Task SendMessageDraftAsync(
        long chatId,
        long draftId,
        int messageThreadId,
        string text,
        bool canStop = true,
        bool keepOnStop = false,
        CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Streams an ephemeral Rich Markdown draft preview (<c>sendRichMessageDraft</c>).
    /// </summary>
    /// <param name="chatId">Target private Telegram chat ID.</param>
    /// <param name="draftId">Non-zero draft identifier animated smoothly across updates.</param>
    /// <param name="messageThreadId">Target thread ID (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).</param>
    /// <param name="richMarkdown">Rich Markdown partial draft.</param>
    /// <param name="canStop">True to show a native Stop button.</param>
    /// <param name="keepOnStop">True to keep the draft briefly visible when stopped.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the best-effort rich draft update.</returns>
    Task SendRichMessageDraftAsync(
        long chatId,
        long draftId,
        int messageThreadId,
        string richMarkdown,
        bool canStop = true,
        bool keepOnStop = false,
        CancellationToken ct = default) =>
        SendMessageDraftAsync(chatId, draftId, messageThreadId, richMarkdown, canStop, keepOnStop, ct);

    /// <summary>
    /// Registers the bot's native Telegram menu command list (<c>setMyCommands</c>) for an optional ISO 639-1 language code.
    /// </summary>
    /// <param name="commands">Ordered list of bot menu commands.</param>
    /// <param name="languageCode">Optional two-letter language code (for example, <c>en</c>, <c>ru</c>, <c>cs</c>), or <see langword="null"/> for default.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the best-effort command registration.</returns>
    Task SetMyCommandsAsync(
        IReadOnlyList<BotMenuCommand> commands,
        string? languageCode = null,
        CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Removes the bot's native Telegram menu command list for an optional ISO 639-1 language code.
    /// </summary>
    /// <param name="languageCode">Optional two-letter language code, or <see langword="null"/> for the default list.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the best-effort command deletion.</returns>
    Task DeleteMyCommandsAsync(string? languageCode = null, CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Retrieves the API token of a Telegram Managed Bot owned by this coordinator bot (<c>getManagedBotToken</c>).
    /// </summary>
    /// <param name="managedBotUserId">Telegram user ID of the managed bot.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The managed bot API token.</returns>
    Task<string> GetManagedBotTokenAsync(
        long managedBotUserId,
        CancellationToken ct = default) =>
        throw new NotSupportedException("GetManagedBotTokenAsync is not supported by this transport.");

    /// <summary>
    /// Configures owner-only access restriction on a Telegram Managed Bot (<c>setManagedBotAccessSettings</c>).
    /// </summary>
    /// <param name="managedBotUserId">Telegram user ID of the managed bot.</param>
    /// <param name="isAccessRestricted">True to restrict access strictly to the owner and <paramref name="addedUserIds"/>.</param>
    /// <param name="addedUserIds">Optional additional allowed user IDs.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the access restriction update.</returns>
    Task SetManagedBotAccessSettingsAsync(
        long managedBotUserId,
        bool isAccessRestricted,
        IReadOnlyList<long>? addedUserIds = null,
        CancellationToken ct = default) =>
        Task.CompletedTask;
}
