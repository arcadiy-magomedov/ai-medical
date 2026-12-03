namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Transport-agnostic payload for Telegram's <c>managed_bot</c> (<c>ManagedBotUpdated</c>) update delivered
/// when a user creates or updates a specialist bot managed by the coordinator bot.
/// </summary>
/// <param name="OwnerTelegramUserId">Telegram user ID of the user who created/owns the managed bot.</param>
/// <param name="ManagedBotUserId">Telegram user ID of the managed specialist bot.</param>
/// <param name="BotUsername">Managed bot username without leading <c>@</c>.</param>
/// <param name="BotDisplayName">Display name of the managed bot.</param>
internal sealed record ManagedBotUpdatePayload(
    long OwnerTelegramUserId,
    long ManagedBotUserId,
    string BotUsername,
    string BotDisplayName);
