using System.Text.RegularExpressions;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Domain.Configuration;

namespace AiMedical.Bot.Host.Observability;

/// <summary>
/// Scrubs <see cref="TelegramOptions.BotToken"/>, <see cref="LlmInferenceOptions.ApiKey"/>,
/// <see cref="LlmInferenceOptions.VerifierApiKey"/>, <c>AIMED__MASTERKEYBASE64</c>, SQLCipher hex keys,
/// Azure APIM subscription keys, bearer credentials, API keys, and <c>/start &lt;token&gt;</c> secrets
/// from all log entries and exception diagnostics (ADR-006, ADR-008 &amp; ADR-010).
/// </summary>
internal sealed partial class BotSecretRedactor
{
    /// <summary>
    /// Canonical replacement marker for redacted credentials.
    /// </summary>
    public const string RedactedMarker = "[REDACTED]";

    private readonly Lock _secretsLock = new();
    private string[] _literalSecrets;

    /// <summary>
    /// Initializes a new instance of the <see cref="BotSecretRedactor"/> class with optional configured secrets.
    /// </summary>
    /// <param name="telegramOptions">Optional Telegram options whose <c>BotToken</c> will be scrubbed.</param>
    /// <param name="inferenceOptions">Optional inference options whose <c>ApiKey</c> and <c>VerifierApiKey</c> will be scrubbed.</param>
    /// <param name="additionalSecrets">Optional additional secret literals (such as <c>AIMED__MASTERKEYBASE64</c>) to scrub.</param>
    /// <param name="miniAppOptions">Optional Mini App options whose <c>HostPublishToken</c> will be scrubbed.</param>
    public BotSecretRedactor(
        TelegramOptions? telegramOptions = null,
        LlmInferenceOptions? inferenceOptions = null,
        IEnumerable<string?>? additionalSecrets = null,
        MiniAppOptions? miniAppOptions = null)
    {
        HashSet<string> collected = new(StringComparer.Ordinal);
        AddCandidate(collected, telegramOptions?.BotToken);
        AddCandidate(collected, inferenceOptions?.ApiKey);
        AddCandidate(collected, inferenceOptions?.VerifierApiKey);
        AddCandidate(collected, miniAppOptions?.HostPublishToken);
        AddCandidate(collected, Environment.GetEnvironmentVariable("AIMED__MASTERKEYBASE64"));
        AddCandidate(collected, Environment.GetEnvironmentVariable("AIMED__MINIAPP__HOSTPUBLISHTOKEN"));
        AddCandidate(collected, Environment.GetEnvironmentVariable("COPILOT_GITHUB_TOKEN"));
        AddCandidate(collected, Environment.GetEnvironmentVariable("GH_TOKEN"));
        AddCandidate(collected, Environment.GetEnvironmentVariable("GITHUB_TOKEN"));

        if (additionalSecrets is not null)
        {
            foreach (string? secret in additionalSecrets)
            {
                AddCandidate(collected, secret);
            }
        }

        _literalSecrets = collected
            .OrderByDescending(static s => s.Length)
            .ToArray();
    }

    /// <summary>
    /// Scrubs configured literal secrets and credential token patterns from <paramref name="input"/>.
    /// </summary>
    /// <param name="input">Raw diagnostic or log text.</param>
    /// <returns>Redacted text safe for structured logs and exception messages.</returns>
    public string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string scrubbed = input;
        string[] snapshot = Volatile.Read(ref _literalSecrets);
        foreach (string secret in snapshot)
        {
            scrubbed = scrubbed.Replace(secret, RedactedMarker, StringComparison.Ordinal);
            string urlEncoded = Uri.EscapeDataString(secret);
            if (!string.Equals(urlEncoded, secret, StringComparison.Ordinal))
            {
                scrubbed = scrubbed.Replace(urlEncoded, RedactedMarker, StringComparison.OrdinalIgnoreCase);
            }
        }

        scrubbed = SecretEnvAssignmentRegex().Replace(scrubbed, "${key}=[REDACTED]");
        scrubbed = SqlCipherPragmaKeyRegex().Replace(scrubbed, "PRAGMA ${pragma} = '[REDACTED]'");
        scrubbed = SqlCipherConnectionPasswordRegex().Replace(scrubbed, "${key}=[REDACTED]");
        scrubbed = SqlCipherHexKeyLiteralRegex().Replace(scrubbed, "x'[REDACTED]'");
        scrubbed = TelegramBotUrlTokenRegex().Replace(scrubbed, "bot[REDACTED_BOT_TOKEN]");
        scrubbed = TelegramRawTokenRegex().Replace(scrubbed, "[REDACTED_BOT_TOKEN]");
        scrubbed = AuthorizationBearerHeaderRegex().Replace(scrubbed, "${key}: Bearer [REDACTED]");
        scrubbed = BearerHeaderRegex().Replace(scrubbed, "Bearer [REDACTED]");
        scrubbed = NonBearerAuthorizationHeaderRegex().Replace(scrubbed, "${key}=[REDACTED]");
        scrubbed = ApiKeyHeaderQueryRegex().Replace(scrubbed, "${key}=[REDACTED]");
        scrubbed = MiniAppFragmentBootKeyRegex().Replace(scrubbed, "${prefix}[REDACTED]");
        scrubbed = GitHubPatRegex().Replace(scrubbed, "[REDACTED]");
        scrubbed = StartCommandInviteRegex().Replace(scrubbed, "/start [REDACTED_INVITE]");

        return scrubbed;
    }

    /// <summary>
    /// Formats a secret-scrubbed summary of <paramref name="exception"/> including inner exception messages without stack-frame secret leaks.
    /// </summary>
    /// <param name="exception">Exception to summarize.</param>
    /// <returns>Redacted exception message.</returns>
    public string RedactException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        List<string> parts = [];
        Exception? current = exception;
        int depth = 0;
        while (current is not null && depth < 5)
        {
            string message = Redact(current.Message);
            parts.Add($"{current.GetType().Name}: {message}");
            current = current.InnerException;
            depth++;
        }

        return string.Join(" --> ", parts);
    }

    /// <summary>
    /// Dynamically registers an additional runtime secret (for example, a fetched Telegram Managed Bot token)
    /// so subsequent logs and exceptions scrub it deterministically.
    /// </summary>
    /// <param name="secret">Secret literal to register.</param>
    public void RegisterDynamicSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        lock (_secretsLock)
        {
            HashSet<string> merged = new(_literalSecrets, StringComparer.Ordinal);
            AddCandidate(merged, secret);
            Volatile.Write(
                ref _literalSecrets,
                merged.OrderByDescending(static s => s.Length).ToArray());
        }
    }

    private static void AddCandidate(HashSet<string> target, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return;
        }

        string trimmed = candidate.Trim();
        if (trimmed.Length >= 4)
        {
            _ = target.Add(trimmed);
            string unpadded = trimmed.TrimEnd('=');
            if (unpadded.Length >= 16 && !string.Equals(unpadded, trimmed, StringComparison.Ordinal))
            {
                _ = target.Add(unpadded);
            }
        }
    }

    [GeneratedRegex(@"\b(?<key>AIMED__MASTERKEYBASE64|AIMED__MINIAPP__HOSTPUBLISHTOKEN|AIMED__INFERENCE__APIKEY|AIMED__INFERENCE__VERIFIERAPIKEY|TELEGRAM__BOTTOKEN|COPILOT_GITHUB_TOKEN|GH_TOKEN|GITHUB_TOKEN)\b[""']?\s*[:=]\s*[""']?(?!\[REDACTED\])[^\s,&;""'\r\n]+[""']?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SecretEnvAssignmentRegex();

    [GeneratedRegex(@"\b(?:(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex GitHubPatRegex();

    [GeneratedRegex(@"\bPRAGMA\s+(?:[A-Za-z0-9_]+\.)?(?<pragma>rekey|hexkey|key)\s*=\s*(?:""x'[0-9A-Fa-f]+'""|'x''[0-9A-Fa-f]+'''|x'[0-9A-Fa-f]+'|""[^""]*""|'[^']*'|[^\s;\r\n]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SqlCipherPragmaKeyRegex();

    [GeneratedRegex(@"\b(?<key>Password|Pwd)\s*=\s*(?:""x'[0-9A-Fa-f]+'""|'x''[0-9A-Fa-f]+'''|x'[0-9A-Fa-f]+'|""[^""]*""|'[^']*'|[^\s;""'\r\n]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SqlCipherConnectionPasswordRegex();

    [GeneratedRegex(@"\bx'[0-9A-Fa-f]{32,}'", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SqlCipherHexKeyLiteralRegex();

    [GeneratedRegex(@"bot\d{6,12}:[A-Za-z0-9_-]{20,80}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TelegramBotUrlTokenRegex();

    [GeneratedRegex(@"\b\d{6,12}:[A-Za-z0-9_-]{20,80}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TelegramRawTokenRegex();

    [GeneratedRegex(@"\b(?<key>Authorization)\b[""']?\s*[:=]\s*[""']?Bearer\s+(?!\[REDACTED\])[A-Za-z0-9._~+/=-]+[""']?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AuthorizationBearerHeaderRegex();

    [GeneratedRegex(@"\bBearer\s+(?!\[REDACTED\])[A-Za-z0-9._~+/=-]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BearerHeaderRegex();

    [GeneratedRegex(@"\b(?<key>Authorization)\b[""']?\s*[:=]\s*(?!Bearer\b)(?!\[REDACTED\])[""']?[^\s,&;""'\r\n]+[""']?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NonBearerAuthorizationHeaderRegex();

    [GeneratedRegex(@"\b(?<key>ocp-apim-subscription-key|x-api-key|x-client-cap|x-host-publish-token|api[_-]?key)\b[""']?\s*[:=]\s*[""']?(?!\[REDACTED\])[^\s,&;""'\r\n]+[""']?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ApiKeyHeaderQueryRegex();

    [GeneratedRegex(@"(?<prefix>[#&]k=)(?!\[REDACTED\])[A-Za-z0-9_-]{16,}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MiniAppFragmentBootKeyRegex();

    [GeneratedRegex(@"/start(?:@[A-Za-z0-9_]+)?\s+\S+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StartCommandInviteRegex();
}
