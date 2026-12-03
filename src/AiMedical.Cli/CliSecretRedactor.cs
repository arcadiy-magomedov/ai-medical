using System.Text.RegularExpressions;
using AiMedical.Storage.Security;

namespace AiMedical.Cli;

internal sealed partial class CliSecretRedactor
{
    private const string RedactedMarker = "[REDACTED]";
    private const int MinLiteralSecretLength = 4;

    private static readonly string[] _secretEnvironmentKeys =
    [
        "TELEGRAM__BOTTOKEN",
        "AIMED__INFERENCE__APIKEY",
        "AIMED__INFERENCE__VERIFIERAPIKEY",
        "AIMED__INFERENCE__PROVIDERS__PRIMARY__APIKEY",
        "AIMED__INFERENCE__PROVIDERS__VERIFIER__APIKEY",
        "COPILOT_GITHUB_TOKEN",
        "GH_TOKEN",
        "GITHUB_TOKEN",
        VaultKeyManager.MasterKeyEnvironmentVariable,
    ];

    private readonly List<string> _knownSecrets = [];

    public CliSecretRedactor(IReadOnlyDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        foreach (string key in _secretEnvironmentKeys)
        {
            string? value = CliConfigurationResolver.GetEnvironmentValue(environment, key);
            RegisterSecret(value);

            if (string.Equals(key, "TELEGRAM__BOTTOKEN", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(value))
            {
                int colonIndex = value.IndexOf(':', StringComparison.Ordinal);
                if (colonIndex >= 0 && colonIndex + 1 < value.Length)
                {
                    RegisterSecret(value[(colonIndex + 1)..]);
                }
            }
        }
    }

    public void RegisterSecret(string? secretValue)
    {
        if (string.IsNullOrWhiteSpace(secretValue))
        {
            return;
        }

        string trimmed = secretValue.Trim();
        if (trimmed.Length < MinLiteralSecretLength)
        {
            return;
        }

        if (!_knownSecrets.Contains(trimmed, StringComparer.Ordinal))
        {
            _knownSecrets.Add(trimmed);
            _knownSecrets.Sort(static (left, right) => right.Length.CompareTo(left.Length));
        }
    }

    public string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string sanitized = input;
        foreach (string secret in _knownSecrets)
        {
            sanitized = sanitized.Replace(secret, RedactedMarker, StringComparison.Ordinal);
        }

        sanitized = TelegramBotUrlRegex().Replace(sanitized, "/bot[REDACTED]");
        sanitized = TelegramTokenPatternRegex().Replace(sanitized, RedactedMarker);
        sanitized = BearerHeaderRegex().Replace(sanitized, "${prefix}[REDACTED]");
        sanitized = ApiKeyAssignmentRegex().Replace(sanitized, "${prefix}[REDACTED]");
        sanitized = SqlCipherHexKeyRegex().Replace(sanitized, "${prefix}[REDACTED]");
        return sanitized;
    }

    [GeneratedRegex(@"/bot\d+:[A-Za-z0-9_-]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TelegramBotUrlRegex();

    [GeneratedRegex(@"\b\d{6,12}:[A-Za-z0-9_-]{16,128}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TelegramTokenPatternRegex();

    [GeneratedRegex(@"(?i)(?<prefix>Bearer\s+)[A-Za-z0-9._~+/=-]+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BearerHeaderRegex();

    [GeneratedRegex(@"(?i)(?<prefix>api[-_]?key\s*[:=]\s*)[^\s,;""']+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ApiKeyAssignmentRegex();

    [GeneratedRegex(@"(?i)(?<prefix>Password\s*=\s*)x'[0-9a-fA-F]+'", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SqlCipherHexKeyRegex();
}
