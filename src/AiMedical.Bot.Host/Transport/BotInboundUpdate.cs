using AiMedical.Domain.Primitives;

namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Transport-agnostic inbound Telegram update model decoupling <c>AiMedical.Bot.Host</c> workflows from live HTTP sockets.
/// </summary>
/// <param name="UpdateId">Monotonic Telegram <c>update_id</c> used for high-water-mark offsets and idempotent deduplication.</param>
/// <param name="ChatId">Telegram chat ID (<c>&gt; 0</c> for private chats; typically <c>&lt; 0</c> for groups/supergroups/channels).</param>
/// <param name="IsPrivateChat">True strictly when <c>Chat.Type == Private</c>.</param>
/// <param name="SenderUserId">Numeric Telegram sender user ID, when present.</param>
/// <param name="MessageThreadId">Normalized Forum Topic thread ID (<c>0</c> for General thread; <c>&gt; 0</c> for Forum Topics).</param>
/// <param name="Text">Optional message text or media caption.</param>
/// <param name="DocumentAttachment">Optional document or photo attachment descriptor (never downloaded automatically).</param>
/// <param name="CallbackQueryId">Optional callback query ID when triggered by an inline button.</param>
/// <param name="CallbackData">Optional compact <c>&lt;= 64</c>-byte callback payload.</param>
/// <param name="MessageId">Optional Telegram message ID (used for inline edits or best-effort sensitive-message deletion).</param>
/// <param name="SenderLanguageCode">Optional IETF/BCP-47 client UI language hint supplied by Telegram.</param>
/// <param name="IsSenderBot">True when the sender is another bot account (always dropped).</param>
/// <param name="HasSenderChat">True when posted on behalf of a channel/anonymous chat rather than a personal user (always dropped).</param>
/// <param name="ManagedBotUpdate">Optional Telegram Managed Bot creation/update payload delivered to the coordinator bot.</param>
/// <param name="StoppedGeneration">Optional Telegram streaming-draft stop event payload.</param>
/// <param name="DedicatedBotPersona">Optional fixed persona when the update arrived on a dedicated Managed Specialist Bot.</param>
/// <param name="WebAppDataJson">Optional structured JSON payload returned by <c>Telegram.WebApp.sendData()</c> (<c>Message.WebAppData.Data</c>).</param>
/// <param name="WebAppButtonText">Optional <c>KeyboardButton.WithWebApp</c> label echoed on <c>Message.WebAppData.ButtonText</c>.</param>
internal sealed record BotInboundUpdate(
    long UpdateId,
    long ChatId,
    bool IsPrivateChat,
    long? SenderUserId,
    int MessageThreadId = 0,
    string? Text = null,
    BotDocumentAttachment? DocumentAttachment = null,
    string? CallbackQueryId = null,
    string? CallbackData = null,
    int? MessageId = null,
    string? SenderLanguageCode = null,
    bool IsSenderBot = false,
    bool HasSenderChat = false,
    ManagedBotUpdatePayload? ManagedBotUpdate = null,
    StoppedGenerationUpdatePayload? StoppedGeneration = null,
    SpecialistPersonaKind? DedicatedBotPersona = null,
    string? WebAppDataJson = null,
    string? WebAppButtonText = null);
