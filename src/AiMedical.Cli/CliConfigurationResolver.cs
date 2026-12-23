using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Security;

namespace AiMedical.Cli;

internal static partial class CliConfigurationResolver
{
    private static readonly string[] _permittedGitIgnoredRootFolders =
    [
        "data",
        "vault",
        "artifacts",
        "TestResults",
        "testresults",
    ];

    public static string? GetEnvironmentValue(IReadOnlyDictionary<string, string?> environment, string key)
    {
        if (environment.TryGetValue(key, out string? exactMatch))
        {
            return exactMatch;
        }

        return environment
            .FirstOrDefault(pair => string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            .Value;
    }

    public static void EnsureTelemetryDisabledForCommand(IReadOnlyDictionary<string, string?> environment)
    {
        string? raw = GetEnvironmentValue(environment, "COPILOT_TELEMETRY_DISABLED");
        if (raw is null)
        {
            return;
        }

        if (!IsTruthyTelemetryDisabled(raw))
        {
            throw new CliCommandException(
                CliExitCode.ConfigurationError,
                "COPILOT_TELEMETRY_DISABLED must evaluate to 'true' or '1'.");
        }
    }

    public static bool IsExplicitTelemetryDisabled(IReadOnlyDictionary<string, string?> environment, out string detail)
    {
        string? raw = GetEnvironmentValue(environment, "COPILOT_TELEMETRY_DISABLED");
        if (string.IsNullOrWhiteSpace(raw))
        {
            detail = "COPILOT_TELEMETRY_DISABLED is unset; must be set to 'true' or '1'.";
            return false;
        }

        if (!IsTruthyTelemetryDisabled(raw))
        {
            detail = $"COPILOT_TELEMETRY_DISABLED='{raw.Trim()}' is invalid; must evaluate to 'true' or '1'.";
            return false;
        }

        detail = $"COPILOT_TELEMETRY_DISABLED={raw.Trim()}";
        return true;
    }

    public static string ResolveAndValidateDataRoot(
        string? cliDataRoot,
        bool cliDataRootExplicitlyProvided,
        IReadOnlyDictionary<string, string?> environment)
    {
        if (cliDataRootExplicitlyProvided && string.IsNullOrWhiteSpace(cliDataRoot))
        {
            throw new CliCommandException(CliExitCode.InvalidUsage, "Option '--data-root' must not be empty or whitespace.");
        }

        string? envDataRoot = GetEnvironmentValue(environment, "AIMED__DATAROOT");
        if (!cliDataRootExplicitlyProvided && envDataRoot is not null && string.IsNullOrWhiteSpace(envDataRoot))
        {
            throw new CliCommandException(CliExitCode.ConfigurationError, "Environment variable 'AIMED__DATAROOT' must not be empty or whitespace.");
        }

        bool isDevelopment = IsDevelopmentEnvironment(environment);
        string rawResolved = DataRootResolver.ResolveCurrentPlatform(cliDataRoot, envDataRoot, isDevelopment);

        if (!TryNormalizeAndValidateDataRootPath(rawResolved, out string canonicalPath, out string? errorReason))
        {
            throw new CliCommandException(CliExitCode.ConfigurationError, errorReason!);
        }

        return canonicalPath;
    }

    public static bool TryResolveDataRootForDoctor(
        string? cliDataRoot,
        bool cliDataRootExplicitlyProvided,
        IReadOnlyDictionary<string, string?> environment,
        out string canonicalDataRoot,
        out string? errorMessage)
    {
        canonicalDataRoot = string.Empty;
        errorMessage = null;

        if (cliDataRootExplicitlyProvided && string.IsNullOrWhiteSpace(cliDataRoot))
        {
            throw new CliCommandException(CliExitCode.InvalidUsage, "Option '--data-root' must not be empty or whitespace.");
        }

        string? envDataRoot = GetEnvironmentValue(environment, "AIMED__DATAROOT");
        if (!cliDataRootExplicitlyProvided && envDataRoot is not null && string.IsNullOrWhiteSpace(envDataRoot))
        {
            errorMessage = "Environment variable 'AIMED__DATAROOT' is set to empty whitespace.";
            return false;
        }

        bool isDevelopment = IsDevelopmentEnvironment(environment);
        string rawResolved = DataRootResolver.ResolveCurrentPlatform(cliDataRoot, envDataRoot, isDevelopment);
        return TryNormalizeAndValidateDataRootPath(rawResolved, out canonicalDataRoot, out errorMessage);
    }

    public static string ResolveAndValidateBotUsername(
        string? cliBotUsername,
        bool cliBotUsernameExplicitlyProvided,
        IReadOnlyDictionary<string, string?> environment)
    {
        if (cliBotUsernameExplicitlyProvided)
        {
            if (string.IsNullOrWhiteSpace(cliBotUsername))
            {
                throw new CliCommandException(CliExitCode.InvalidUsage, "Option '--bot-username' must not be empty.");
            }

            string trimmedCli = cliBotUsername.Trim();
            if (!IsValidBotUsername(trimmedCli))
            {
                throw new CliCommandException(
                    CliExitCode.InvalidUsage,
                    "Option '--bot-username' must match '^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$' without a leading '@'.");
            }

            return trimmedCli;
        }

        string? envBotUsername = GetEnvironmentValue(environment, "TELEGRAM__BOTUSERNAME");
        if (string.IsNullOrWhiteSpace(envBotUsername))
        {
            throw new CliCommandException(
                CliExitCode.ConfigurationError,
                "Missing required bot username: set 'TELEGRAM__BOTUSERNAME' or pass '--bot-username <username>'.");
        }

        string trimmedEnv = envBotUsername.Trim();
        if (!IsValidBotUsername(trimmedEnv))
        {
            throw new CliCommandException(
                CliExitCode.ConfigurationError,
                "TELEGRAM__BOTUSERNAME must match '^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$' without a leading '@'.");
        }

        return trimmedEnv;
    }

    public static bool IsValidBotUsername(string? candidate) =>
        !string.IsNullOrWhiteSpace(candidate) && BotUsernameRegex().IsMatch(candidate);

    public static int ResolveAndValidateTtlMinutes(
        int? cliTtlMinutes,
        IReadOnlyDictionary<string, string?> environment)
    {
        if (cliTtlMinutes.HasValue)
        {
            if (cliTtlMinutes.Value is < OnboardingInviteRecord.MinTtlMinutes or > OnboardingInviteRecord.MaxTtlMinutes)
            {
                throw new CliCommandException(
                    CliExitCode.InvalidUsage,
                    $"Option '--ttl-minutes' must be between {OnboardingInviteRecord.MinTtlMinutes} and {OnboardingInviteRecord.MaxTtlMinutes}.");
            }

            return cliTtlMinutes.Value;
        }

        string? envTtl = GetEnvironmentValue(environment, "AIMED__INVITETTLMINUTES");
        if (!string.IsNullOrWhiteSpace(envTtl))
        {
            if (!int.TryParse(envTtl.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTtl)
                || parsedTtl is < OnboardingInviteRecord.MinTtlMinutes or > OnboardingInviteRecord.MaxTtlMinutes)
            {
                throw new CliCommandException(
                    CliExitCode.ConfigurationError,
                    $"Environment variable 'AIMED__INVITETTLMINUTES' must be an integer between {OnboardingInviteRecord.MinTtlMinutes} and {OnboardingInviteRecord.MaxTtlMinutes}.");
            }

            return parsedTtl;
        }

        return OnboardingInviteRecord.DefaultTtlMinutes;
    }

    public static VaultKeyManager CreateVaultKeyManager(
        string canonicalDataRoot,
        IReadOnlyDictionary<string, string?> environment)
    {
        string? masterKeyBase64 = GetEnvironmentValue(environment, VaultKeyManager.MasterKeyEnvironmentVariable);
        try
        {
            return new VaultKeyManager(
                canonicalDataRoot,
                explicitMasterKey: null,
                environmentMasterKeyBase64: masterKeyBase64);
        }
        catch (ArgumentException ex)
        {
            throw new CliCommandException(CliExitCode.ConfigurationError, ex.Message, ex);
        }
    }

    public static bool TryBindInferenceOptions(
        IReadOnlyDictionary<string, string?> environment,
        out LlmInferenceOptions options,
        out IReadOnlyList<string> bindingErrors)
    {
        List<string> errors = [];
        LlmInferenceMode mode = ParseOptionalEnum(environment, "AIMED__INFERENCE__MODE", LlmInferenceMode.Copilot, errors);
        InferenceWireApi wireApi = ParseOptionalEnum(environment, "AIMED__INFERENCE__WIREAPI", InferenceWireApi.Responses, errors);
        InferenceWireApi? verifierWireApi = ParseNullableEnum<InferenceWireApi>(environment, "AIMED__INFERENCE__VERIFIERWIREAPI", errors);

        InferenceAuthMode defaultAuth = mode == LlmInferenceMode.AzureFoundry
            ? InferenceAuthMode.EntraId
            : InferenceAuthMode.None;
        InferenceAuthMode auth = ParseOptionalEnum(environment, "AIMED__INFERENCE__AUTH", defaultAuth, errors);
        InferenceAuthMode? verifierAuth = ParseNullableEnum<InferenceAuthMode>(environment, "AIMED__INFERENCE__VERIFIERAUTH", errors);

        bool allowLoopbackHttp = ParseOptionalBoolean(environment, "AIMED__INFERENCE__ALLOWLOOPBACKHTTP", defaultValue: false, errors);

        string? rawModel = GetEnvironmentValue(environment, "AIMED__INFERENCE__MODEL");
        string? rawVerifierModel = GetEnvironmentValue(environment, "AIMED__INFERENCE__VERIFIERMODEL");
        string defaultPrimaryModel = mode == LlmInferenceMode.Copilot ? "auto" : "gpt-5.3-codex";
        string defaultVerifierModel = mode == LlmInferenceMode.Copilot ? "auto" : "gpt-5.6-luna";
        string? primaryApiKey = FirstNonEmpty(
            GetEnvironmentValue(environment, "AIMED__INFERENCE__APIKEY"),
            GetEnvironmentValue(environment, "AIMED__INFERENCE__PROVIDERS__PRIMARY__APIKEY"));
        string? verifierApiKey = FirstNonEmpty(
            GetEnvironmentValue(environment, "AIMED__INFERENCE__VERIFIERAPIKEY"),
            GetEnvironmentValue(environment, "AIMED__INFERENCE__PROVIDERS__VERIFIER__APIKEY"));
        string? verifierBaseUrl = FirstNonEmpty(
            GetEnvironmentValue(environment, "AIMED__INFERENCE__VERIFIERBASEURL"),
            GetEnvironmentValue(environment, "AIMED__INFERENCE__PROVIDERS__VERIFIER__BASEURL"));

        options = new LlmInferenceOptions
        {
            Mode = mode,
            BaseUrl = NullIfBlank(GetEnvironmentValue(environment, "AIMED__INFERENCE__BASEURL")),
            AllowLoopbackHttp = allowLoopbackHttp,
            Model = rawModel is null ? defaultPrimaryModel : rawModel,
            DialogueModel = NullIfBlank(GetEnvironmentValue(environment, "AIMED__INFERENCE__DIALOGUEMODEL")),
            DialogueReasoningEffort = ParseOptionalEnum(environment, "AIMED__INFERENCE__DIALOGUEREASONINGEFFORT", InferenceReasoningEffort.Low, errors),
            ClinicalReasoningEffort = ParseOptionalEnum(environment, "AIMED__INFERENCE__CLINICALREASONINGEFFORT", InferenceReasoningEffort.Medium, errors),
            ExtractionVisionModel = NullIfBlank(GetEnvironmentValue(environment, "AIMED__INFERENCE__EXTRACTIONVISIONMODEL")),
            VerifierBaseUrl = verifierBaseUrl,
            VerifierModel = rawVerifierModel is null ? defaultVerifierModel : rawVerifierModel,
            VerifierProviderType = NullIfBlank(GetEnvironmentValue(environment, "AIMED__INFERENCE__VERIFIERPROVIDERTYPE")),
            WireApi = wireApi,
            VerifierWireApi = verifierWireApi,
            Auth = auth,
            VerifierAuth = verifierAuth,
            ApiKey = primaryApiKey,
            VerifierApiKey = verifierApiKey,
            AzureApiVersion = NullIfBlank(GetEnvironmentValue(environment, "AIMED__INFERENCE__AZUREAPIVERSION")),
        };

        bindingErrors = errors;
        return errors.Count == 0;
    }

    private static TEnum ParseOptionalEnum<TEnum>(
        IReadOnlyDictionary<string, string?> environment,
        string key,
        TEnum defaultValue,
        List<string> errors)
        where TEnum : struct, Enum
    {
        string? raw = GetEnvironmentValue(environment, key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        return TryParseSnakeCaseEnum(raw, out TEnum parsed)
            ? parsed
            : RecordEnumError(key, raw, defaultValue, errors);
    }

    private static TEnum? ParseNullableEnum<TEnum>(
        IReadOnlyDictionary<string, string?> environment,
        string key,
        List<string> errors)
        where TEnum : struct, Enum
    {
        string? raw = GetEnvironmentValue(environment, key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (TryParseSnakeCaseEnum(raw, out TEnum parsed))
        {
            return parsed;
        }

        errors.Add($"Environment variable '{key}' has invalid value '{raw.Trim()}'.");
        return null;
    }

    private static TEnum RecordEnumError<TEnum>(string key, string raw, TEnum fallback, List<string> errors)
        where TEnum : struct, Enum
    {
        errors.Add($"Environment variable '{key}' has invalid value '{raw.Trim()}'.");
        return fallback;
    }

    public static bool TryParseSnakeCaseEnum<TEnum>(string raw, out TEnum result)
        where TEnum : struct, Enum
    {
        try
        {
            TypeConverter converter = new SnakeCaseEnumTypeConverter<TEnum>();
            if (converter.ConvertFromInvariantString(raw.Trim()) is TEnum converted)
            {
                result = converted;
                return true;
            }
        }
        catch (FormatException)
        {
            // Fall through to false below.
        }

        result = default;
        return false;
    }

    public static string FormatWireEnum<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        TypeConverter converter = new SnakeCaseEnumTypeConverter<TEnum>();
        return converter.ConvertToInvariantString(value) ?? value.ToString();
    }

    private static bool ParseOptionalBoolean(
        IReadOnlyDictionary<string, string?> environment,
        string key,
        bool defaultValue,
        List<string> errors)
    {
        string? raw = GetEnvironmentValue(environment, key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        string trimmed = raw.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "1", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "0", StringComparison.Ordinal))
        {
            return false;
        }

        errors.Add($"Environment variable '{key}' must be 'true' or 'false'.");
        return defaultValue;
    }

    private static bool IsTruthyTelemetryDisabled(string raw)
    {
        string trimmed = raw.Trim();
        return string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "1", StringComparison.Ordinal);
    }

    private static bool IsDevelopmentEnvironment(IReadOnlyDictionary<string, string?> environment)
    {
        string? dotnetEnv = FirstNonEmpty(
            GetEnvironmentValue(environment, "DOTNET_ENVIRONMENT"),
            GetEnvironmentValue(environment, "ASPNETCORE_ENVIRONMENT"));
        return string.Equals(dotnetEnv?.Trim(), "Development", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryNormalizeAndValidateDataRootPath(
        string rawPath,
        out string canonicalPath,
        out string? errorReason)
    {
        canonicalPath = string.Empty;
        errorReason = null;

        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0', StringComparison.Ordinal))
        {
            errorReason = "DataRoot path is empty or contains invalid characters.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(rawPath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorReason = $"DataRoot path is invalid: {ex.Message}";
            return false;
        }

        if (IsInsideGitTrackedPath(fullPath))
        {
            errorReason = $"DataRoot '{fullPath}' resolves inside a git-tracked repository path; select a dedicated path outside tracked repository directories.";
            return false;
        }

        canonicalPath = fullPath;
        return true;
    }

    private static bool IsInsideGitTrackedPath(string fullDataRoot)
    {
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string? gitRepoRoot = FindEnclosingGitRepositoryRoot(fullDataRoot);
        if (gitRepoRoot is null)
        {
            return false;
        }

        string normalizedRepo = gitRepoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedTarget = fullDataRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(normalizedTarget, normalizedRepo, pathComparison))
        {
            return true;
        }

        string relative = Path.GetRelativePath(normalizedRepo, normalizedTarget);
        string[] segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || string.Equals(segments[0], ".git", pathComparison))
        {
            return true;
        }

        string gitIgnorePath = Path.Combine(normalizedRepo, ".gitignore");
        if (!File.Exists(gitIgnorePath))
        {
            return true;
        }

        return !_permittedGitIgnoredRootFolders.Contains(segments[0], OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    private static string? FindEnclosingGitRepositoryRoot(string startPath)
    {
        DirectoryInfo? cursor;
        try
        {
            cursor = new DirectoryInfo(startPath);
        }
        catch (ArgumentException)
        {
            return null;
        }

        while (cursor is not null)
        {
            string gitEntry = Path.Combine(cursor.FullName, ".git");
            if (Directory.Exists(gitEntry) || File.Exists(gitEntry))
            {
                return cursor.FullName;
            }

            cursor = cursor.Parent;
        }

        return null;
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? FirstNonEmpty(string? primary, string? fallback) =>
        !string.IsNullOrWhiteSpace(primary) ? primary.Trim() : NullIfBlank(fallback);

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BotUsernameRegex();
}
