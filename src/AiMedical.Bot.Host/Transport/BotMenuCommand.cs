namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Represents a Telegram bot menu command registered via <c>setMyCommands</c>.
/// </summary>
/// <param name="Command">Lowercase command name without leading slash (1..32 characters).</param>
/// <param name="Description">Concise localized command description.</param>
internal sealed record BotMenuCommand(
    string Command,
    string Description);
