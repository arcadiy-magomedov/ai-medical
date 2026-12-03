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
}
