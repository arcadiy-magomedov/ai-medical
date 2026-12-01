using System.Collections;

namespace AiMedical.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        Dictionary<string, string?> environment = new(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && !string.IsNullOrWhiteSpace(key))
            {
                environment[key] = entry.Value as string;
            }
        }

        using CancellationTokenSource cts = new();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };

        Console.CancelKeyPress += handler;
        try
        {
            return await CliApplication.RunAsync(
                args,
                Console.Out,
                Console.Error,
                environment,
                TimeProvider.System,
                httpHandler: null,
                tokenCredentialOverride: null,
                cancellationToken: cts.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }
}
