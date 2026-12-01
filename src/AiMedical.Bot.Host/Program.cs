using AiMedical.Bot.Host.Hosting;

namespace AiMedical.Bot.Host;

internal static class Program
{
    private static Task<int> Main(string[] args) => BotHostCommandLine.RunAsync(args);
}
