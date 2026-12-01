namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Represents verified bot identity metadata returned by <c>getMe</c>.
/// </summary>
/// <param name="BotId">Numeric Telegram bot account ID.</param>
/// <param name="Username">Bot username without leading <c>@</c>.</param>
/// <param name="HasTopicsEnabled">True when Telegram Bot API 9.4 Private-Chat Forum Topics are enabled in <c>@BotFather</c>.</param>
internal sealed record BotIdentityDto(
    long BotId,
    string Username,
    bool HasTopicsEnabled);
