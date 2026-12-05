using System.Collections;
using System.CommandLine;
using System.CommandLine.Help;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Observability;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.Hosting;

/// <summary>
/// <c>System.CommandLine</c> (<c>3.0.0</c>) startup entry point for <c>AiMedical.Bot.Host</c> supporting
/// <c>--data-root &lt;path&gt;</c> (ADR-011 3-tier precedence), <c>-h|--help</c>, and <c>--version</c>
/// with zero ambient standard-I/O static coupling and zero inbound TCP/HTTP listeners.
/// </summary>
internal static partial class BotHostCommandLine
{
    /// <summary>
    /// Exit code returned when the host stops cleanly or completes <c>--help</c> / <c>--version</c>.
    /// </summary>
    public const int ExitSuccess = 0;

    /// <summary>
    /// Exit code returned on unhandled runtime failure.
    /// </summary>
    public const int ExitUnexpectedError = 1;

    /// <summary>
    /// Exit code returned when invalid CLI arguments are supplied.
    /// </summary>
    public const int ExitInvalidUsage = 2;

    /// <summary>
    /// Exit code returned when startup configuration validation fails.
    /// </summary>
    public const int ExitConfigurationError = 3;

    /// <summary>
    /// Resolves the effective <c>{DataRoot}</c> directory from <c>--data-root</c>, <c>AIMED__DATAROOT</c>,
    /// and <c>DOTNET_ENVIRONMENT</c> using <see cref="DataRootResolver"/>.
    /// </summary>
    /// <param name="cliDataRoot">Optional <c>--data-root</c> CLI flag value (Tier 1).</param>
    /// <param name="environment">Environment variable dictionary (Tier 2 &amp; Tier 3).</param>
    /// <returns>The resolved <c>DataRoot</c> directory path.</returns>
    public static string ResolveEffectiveDataRoot(
        string? cliDataRoot,
        IReadOnlyDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? envDataRoot = GetEnv(environment, "AIMED__DATAROOT");
        string? dotnetEnv = GetEnv(environment, "DOTNET_ENVIRONMENT") ?? GetEnv(environment, "ASPNETCORE_ENVIRONMENT");
        bool isDevelopment = string.Equals(dotnetEnv, "Development", StringComparison.OrdinalIgnoreCase);
        return DataRootResolver.ResolveCurrentPlatform(cliDataRoot, envDataRoot, isDevelopment);
    }

    /// <summary>
    /// Parses CLI arguments via <c>System.CommandLine</c> (<c>3.0.0</c>) and runs the outbound-polling host until cancelled.
    /// </summary>
    /// <param name="args">Command-line token array.</param>
    /// <param name="output">Optional output writer for <c>--help</c> / <c>--version</c> test capture.</param>
    /// <param name="error">Optional error writer for diagnostic capture.</param>
    /// <param name="environmentOverride">Optional environment variable map override.</param>
    /// <param name="configureOverrides">Optional DI service override callback for in-memory host testing.</param>
    /// <param name="timeProvider">Optional deterministic clock source.</param>
    /// <param name="cancellationToken">Cancellation token governing host shutdown.</param>
    /// <returns>Process exit code (<c>0</c>, <c>1</c>, <c>2</c>, or <c>3</c>).</returns>
    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Testable host entry point supporting optional output writers, environment dictionary, DI overrides, clock, and cancellation token.")]
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Process boundary translates startup/runtime exceptions into secret-redacted exit codes.")]
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter? output = null,
        TextWriter? error = null,
        IReadOnlyDictionary<string, string?>? environmentOverride = null,
        Action<IServiceCollection>? configureOverrides = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        IReadOnlyDictionary<string, string?> env = environmentOverride ?? SnapshotProcessEnvironment();
        List<string> bindingErrors = [];
        (TelegramOptions tgOptions, LlmInferenceOptions infOptions) = BindCredentialsAndInferenceOptions(env, bindingErrors);
        MiniAppOptions miniAppOptions = BindMiniAppOptions(env, bindingErrors);
        BotSecretRedactor redactor = new(
            tgOptions,
            infOptions,
            [
                GetEnv(env, "AIMED__MASTERKEYBASE64"),
                GetEnv(env, "COPILOT_GITHUB_TOKEN"),
                GetEnv(env, "GH_TOKEN"),
                GetEnv(env, "GITHUB_TOKEN"),
            ],
            miniAppOptions);

        (RootCommand rootCommand, Func<int> readHostExitCode) = CreateRootCommand(
            env,
            tgOptions,
            infOptions,
            miniAppOptions,
            bindingErrors,
            redactor,
            error,
            configureOverrides,
            timeProvider);

        return await InvokeParsedCommandAsync(rootCommand, readHostExitCode, args, output, error, redactor, cancellationToken)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal root command builder capturing host options and DI test overrides.")]
    private static (RootCommand Command, Func<int> ReadHostExitCode) CreateRootCommand(
        IReadOnlyDictionary<string, string?> env,
        TelegramOptions tgOptions,
        LlmInferenceOptions infOptions,
        MiniAppOptions miniAppOptions,
        IReadOnlyList<string> bindingErrors,
        BotSecretRedactor redactor,
        TextWriter? error,
        Action<IServiceCollection>? configureOverrides,
        TimeProvider? timeProvider)
    {
        Option<string?> dataRootOption = new("--data-root")
        {
            Description = "Override AIMED__DATAROOT vault directory path (Tier 1 precedence)",
            HelpName = "path",
        };

        RootCommand rootCommand = new("Zero-inbound-port Telegram Bot worker host using outbound HTTPS long-polling.");
        rootCommand.Options.Add(dataRootOption);

        int hostExitCode = ExitSuccess;
        rootCommand.SetAction(async (parseResult, ct) =>
        {
            string? cliDataRoot = parseResult.GetValue(dataRootOption);
            hostExitCode = await BuildAndRunHostAsync(
                cliDataRoot,
                env,
                tgOptions,
                infOptions,
                miniAppOptions,
                bindingErrors,
                redactor,
                error,
                configureOverrides,
                timeProvider,
                ct).ConfigureAwait(false);
        });

        return (rootCommand, () => hostExitCode);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal CLI parse/invoke helper forwarding streams, redactor, and cancellation token.")]
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Process boundary translates startup/runtime exceptions into secret-redacted exit codes.")]
    private static async Task<int> InvokeParsedCommandAsync(
        RootCommand rootCommand,
        Func<int> readHostExitCode,
        string[] args,
        TextWriter? output,
        TextWriter? error,
        BotSecretRedactor redactor,
        CancellationToken cancellationToken)
    {
        ParseResult parsed = rootCommand.Parse(args);
        InvocationConfiguration? invocationConfig = CreateOptionalInvocationConfig(output, error);

        if (parsed.Action is HelpAction || IsVersionInvocation(parsed))
        {
            return invocationConfig is null
                ? await parsed.InvokeAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
                : await parsed.InvokeAsync(invocationConfig, cancellationToken).ConfigureAwait(false);
        }

        if (parsed.Errors.Count > 0)
        {
            if (error is not null)
            {
                string joined = string.Join(" ", parsed.Errors.Select(static e => e.Message));
                await error.WriteLineAsync(redactor.Redact(joined)).ConfigureAwait(false);
            }

            return ExitInvalidUsage;
        }

        try
        {
            int commandResult = invocationConfig is null
                ? await parsed.InvokeAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
                : await parsed.InvokeAsync(invocationConfig, cancellationToken).ConfigureAwait(false);

            int hostExitCode = readHostExitCode();
            return hostExitCode != ExitSuccess ? hostExitCode : commandResult;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExitSuccess;
        }
        catch (Exception ex)
        {
            if (error is not null)
            {
                await error.WriteLineAsync(redactor.RedactException(ex)).ConfigureAwait(false);
            }

            return ExitUnexpectedError;
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal host startup runner forwarding resolved options, redactor, and test overrides.")]
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Maps OptionsValidationException and runtime startup errors to redacted exit codes.")]
    private static async Task<int> BuildAndRunHostAsync(
        string? cliDataRoot,
        IReadOnlyDictionary<string, string?> env,
        TelegramOptions tgOptions,
        LlmInferenceOptions infOptions,
        MiniAppOptions miniAppOptions,
        IReadOnlyList<string> credentialAndInferenceBindingErrors,
        BotSecretRedactor redactor,
        TextWriter? error,
        Action<IServiceCollection>? configureOverrides,
        TimeProvider? timeProvider,
        CancellationToken ct)
    {
        List<string> validationErrors = [.. credentialAndInferenceBindingErrors];
        AiMedHostOptions hostOptions = BindHostOptions(cliDataRoot, env, validationErrors);
        ValidateAllStartupOptions(tgOptions, hostOptions, infOptions, miniAppOptions, validationErrors);

        if (validationErrors.Count > 0)
        {
            string redactedErrors = redactor.Redact(string.Join(" ", validationErrors));
            await ReportStartupConfigurationFailureAsync(redactedErrors, redactor, error, configureOverrides).ConfigureAwait(false);
            return ExitConfigurationError;
        }

        HostApplicationBuilder builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
        });

        builder.Services.AddSingleton(redactor);
        builder.Logging.AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ ";
        });
        builder.Services.AddAiMedicalBotHost(tgOptions, hostOptions, infOptions, timeProvider, miniAppOptions);
        configureOverrides?.Invoke(builder.Services);
        builder.Services.UseRedactingLoggerProviders();

        return await RunBuiltHostUntilShutdownAsync(builder.Build(), ct).ConfigureAwait(false);
    }

    private static void ValidateAllStartupOptions(
        TelegramOptions tgOptions,
        AiMedHostOptions hostOptions,
        LlmInferenceOptions infOptions,
        MiniAppOptions miniAppOptions,
        List<string> validationErrors)
    {
        BotHostOptionsValidator validator = new();
        AppendOptionFailures(validator.Validate(Options.DefaultName, tgOptions), validationErrors);
        AppendOptionFailures(validator.Validate(Options.DefaultName, hostOptions), validationErrors);
        AppendOptionFailures(validator.Validate(Options.DefaultName, infOptions), validationErrors);
        AppendOptionFailures(validator.Validate(Options.DefaultName, miniAppOptions), validationErrors);
    }

    private static void AppendOptionFailures(ValidateOptionsResult result, List<string> target)
    {
        if (result.Failed && result.Failures is not null)
        {
            target.AddRange(result.Failures);
        }
    }

    private static async Task<int> RunBuiltHostUntilShutdownAsync(IHost host, CancellationToken ct)
    {
        try
        {
            await host.StartAsync(ct).ConfigureAwait(false);
            await host.WaitForShutdownAsync(ct).ConfigureAwait(false);
            return ExitSuccess;
        }
        finally
        {
            if (host is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                host.Dispose();
            }
        }
    }

    private static async Task ReportStartupConfigurationFailureAsync(
        string redactedErrors,
        BotSecretRedactor redactor,
        TextWriter? error,
        Action<IServiceCollection>? configureOverrides)
    {
        if (error is not null)
        {
            await error.WriteLineAsync(redactedErrors).ConfigureAwait(false);
        }

        ServiceCollection diagnosticServices = new();
        diagnosticServices.AddSingleton(redactor);
        diagnosticServices.AddLogging(logging => logging.AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ ";
        }));
        configureOverrides?.Invoke(diagnosticServices);
        diagnosticServices.UseRedactingLoggerProviders();

        ServiceProvider diagnosticProvider = diagnosticServices.BuildServiceProvider();
        await using (diagnosticProvider.ConfigureAwait(false))
        {
            ILogger logger = diagnosticProvider.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(BotHostCommandLine));
            LogStartupConfigurationFailure(logger, redactedErrors);
        }
    }

    internal static AiMedHostOptions BindHostOptions(string? cliDataRoot, IReadOnlyDictionary<string, string?> env)
    {
        List<string> errors = [];
        AiMedHostOptions bound = BindHostOptions(cliDataRoot, env, errors);
        if (errors.Count > 0)
        {
            throw new FormatException(string.Join(" ", errors));
        }

        return bound;
    }

    internal static AiMedHostOptions BindHostOptions(
        string? cliDataRoot,
        IReadOnlyDictionary<string, string?> env,
        ICollection<string> bindingErrors)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(bindingErrors);

        string resolvedDataRoot = ResolveEffectiveDataRoot(cliDataRoot, env);
        int ttlMinutes = 30;
        string? rawTtl = GetEnv(env, "AIMED__INVITETTLMINUTES");
        if (!string.IsNullOrWhiteSpace(rawTtl))
        {
            if (int.TryParse(rawTtl.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTtl))
            {
                ttlMinutes = parsedTtl;
            }
            else
            {
                bindingErrors.Add("AIMED__INVITETTLMINUTES specifies an invalid integer value.");
            }
        }

        string? rawTelemetry = GetEnv(env, "COPILOT_TELEMETRY_DISABLED");
        bool telemetryDisabled = string.Equals(rawTelemetry?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawTelemetry?.Trim(), "1", StringComparison.Ordinal);

        string? gitHubToken = NullIfBlank(GetEnv(env, "COPILOT_GITHUB_TOKEN"))
            ?? NullIfBlank(GetEnv(env, "GH_TOKEN"))
            ?? NullIfBlank(GetEnv(env, "GITHUB_TOKEN"));

        return new AiMedHostOptions
        {
            DataRoot = resolvedDataRoot,
            InviteTtlMinutes = ttlMinutes,
            CopilotTelemetryDisabled = telemetryDisabled,
            GitHubToken = gitHubToken,
        };
    }

    internal static (TelegramOptions Telegram, LlmInferenceOptions Inference) BindCredentialsAndInferenceOptions(
        IReadOnlyDictionary<string, string?> env)
    {
        List<string> errors = [];
        (TelegramOptions tg, LlmInferenceOptions inf) = BindCredentialsAndInferenceOptions(env, errors);
        if (errors.Count > 0)
        {
            throw new FormatException(string.Join(" ", errors));
        }

        return (tg, inf);
    }

    internal static (TelegramOptions Telegram, LlmInferenceOptions Inference) BindCredentialsAndInferenceOptions(
        IReadOnlyDictionary<string, string?> env,
        ICollection<string> bindingErrors)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(bindingErrors);

        TelegramOptions tg = BindTelegramOptions(env);
        LlmInferenceOptions inf = BindInferenceOptions(env, bindingErrors);
        return (tg, inf);
    }

    internal static MiniAppOptions BindMiniAppOptions(
        IReadOnlyDictionary<string, string?> env,
        ICollection<string>? bindingErrors = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        List<string> sink = [];
        ICollection<string> errors = bindingErrors ?? sink;

        bool enabled = TryParseStrictBoolean(GetEnv(env, "AIMED__MINIAPP__ENABLED"), "AIMED__MINIAPP__ENABLED", fallback: false, errors);
        bool allowLoopback = TryParseStrictBoolean(GetEnv(env, "AIMED__MINIAPP__ALLOWLOOPBACKHTTP"), "AIMED__MINIAPP__ALLOWLOOPBACKHTTP", fallback: false, errors);
        int ttlMinutes = ParseOptionalInt(GetEnv(env, "AIMED__MINIAPP__SESSIONTTLMINUTES"), "AIMED__MINIAPP__SESSIONTTLMINUTES", 1440, errors);
        int pollWait = ParseOptionalInt(GetEnv(env, "AIMED__MINIAPP__POLLWAITSECONDS"), "AIMED__MINIAPP__POLLWAITSECONDS", 25, errors);

        return new MiniAppOptions
        {
            Enabled = enabled,
            PublicBaseUrl = NullIfBlank(GetEnv(env, "AIMED__MINIAPP__PUBLICBASEURL")),
            RelayBaseUrl = NullIfBlank(GetEnv(env, "AIMED__MINIAPP__RELAYBASEURL")),
            HostPublishToken = NullIfBlank(GetEnv(env, "AIMED__MINIAPP__HOSTPUBLISHTOKEN")),
            SessionTtlMinutes = ttlMinutes,
            PollWaitSeconds = pollWait,
            AllowLoopbackHttp = allowLoopback,
        };
    }

    private static int ParseOptionalInt(string? raw, string envVarName, int fallback, ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        errors.Add($"{envVarName} specifies an invalid integer value.");
        return fallback;
    }

    private static TelegramOptions BindTelegramOptions(IReadOnlyDictionary<string, string?> env) =>
        new()
        {
            BotToken = GetEnv(env, "TELEGRAM__BOTTOKEN")?.Trim() ?? string.Empty,
            BotUsername = GetEnv(env, "TELEGRAM__BOTUSERNAME")?.Trim() ?? string.Empty,
        };

    private static LlmInferenceOptions BindInferenceOptions(
        IReadOnlyDictionary<string, string?> env,
        ICollection<string> bindingErrors)
    {
        LlmInferenceMode mode = ParseStrictSnakeEnum(GetEnv(env, "AIMED__INFERENCE__MODE"), "AIMED__INFERENCE__MODE", LlmInferenceMode.Copilot, bindingErrors);
        InferenceWireApi wireApi = ParseStrictSnakeEnum(GetEnv(env, "AIMED__INFERENCE__WIREAPI"), "AIMED__INFERENCE__WIREAPI", InferenceWireApi.Responses, bindingErrors);
        InferenceWireApi? verifierWireApi = ParseOptionalStrictSnakeEnum<InferenceWireApi>(GetEnv(env, "AIMED__INFERENCE__VERIFIERWIREAPI"), "AIMED__INFERENCE__VERIFIERWIREAPI", bindingErrors);
        InferenceAuthMode defaultAuth = mode == LlmInferenceMode.AzureFoundry ? InferenceAuthMode.EntraId : InferenceAuthMode.None;
        InferenceAuthMode auth = ParseStrictSnakeEnum(GetEnv(env, "AIMED__INFERENCE__AUTH"), "AIMED__INFERENCE__AUTH", defaultAuth, bindingErrors);
        InferenceAuthMode? verifierAuth = ParseOptionalStrictSnakeEnum<InferenceAuthMode>(GetEnv(env, "AIMED__INFERENCE__VERIFIERAUTH"), "AIMED__INFERENCE__VERIFIERAUTH", bindingErrors);
        bool allowLoopback = TryParseStrictBoolean(GetEnv(env, "AIMED__INFERENCE__ALLOWLOOPBACKHTTP"), "AIMED__INFERENCE__ALLOWLOOPBACKHTTP", fallback: false, bindingErrors);
        string defaultPrimaryModel = mode == LlmInferenceMode.Copilot ? "auto" : "gpt-5.3-codex";
        string defaultVerifierModel = mode == LlmInferenceMode.Copilot ? "auto" : "gpt-5.6-luna";

        return new LlmInferenceOptions
        {
            Mode = mode,
            BaseUrl = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__BASEURL")),
            Model = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__MODEL")) ?? defaultPrimaryModel,
            ExtractionVisionModel = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__EXTRACTIONVISIONMODEL")),
            VerifierBaseUrl = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__VERIFIERBASEURL")),
            VerifierModel = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__VERIFIERMODEL")) ?? defaultVerifierModel,
            VerifierProviderType = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__VERIFIERPROVIDERTYPE")),
            WireApi = wireApi,
            VerifierWireApi = verifierWireApi,
            Auth = auth,
            VerifierAuth = verifierAuth,
            ApiKey = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__APIKEY")),
            VerifierApiKey = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__VERIFIERAPIKEY")),
            AzureApiVersion = NullIfBlank(GetEnv(env, "AIMED__INFERENCE__AZUREAPIVERSION")),
            AllowLoopbackHttp = allowLoopback,
        };
    }

    private static TEnum ParseStrictSnakeEnum<TEnum>(
        string? raw,
        string envVarName,
        TEnum fallback,
        ICollection<string> bindingErrors)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (TryConvertSnakeEnum(raw, out TEnum parsed))
        {
            return parsed;
        }

        bindingErrors.Add($"{envVarName} specifies an invalid {typeof(TEnum).Name} value.");
        return fallback;
    }

    private static TEnum? ParseOptionalStrictSnakeEnum<TEnum>(
        string? raw,
        string envVarName,
        ICollection<string> bindingErrors)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (TryConvertSnakeEnum(raw, out TEnum parsed))
        {
            return parsed;
        }

        bindingErrors.Add($"{envVarName} specifies an invalid {typeof(TEnum).Name} value.");
        return null;
    }

    private static bool TryConvertSnakeEnum<TEnum>(string raw, out TEnum parsed)
        where TEnum : struct, Enum
    {
        TypeConverter converter = TypeDescriptor.GetConverter(typeof(TEnum));
        if (converter.CanConvertFrom(typeof(string)))
        {
            try
            {
                if (converter.ConvertFromInvariantString(raw.Trim()) is TEnum converted && Enum.IsDefined(converted))
                {
                    parsed = converted;
                    return true;
                }
            }
            catch (FormatException)
            {
                // Handled below by returning false for fail-closed configuration validation.
            }
            catch (NotSupportedException)
            {
                // Handled below by returning false for fail-closed configuration validation.
            }
        }

        parsed = default;
        return false;
    }

    private static bool TryParseStrictBoolean(
        string? raw,
        string envVarName,
        bool fallback,
        ICollection<string> bindingErrors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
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

        bindingErrors.Add($"{envVarName} specifies an invalid boolean value; expected 'true', 'false', '1', or '0'.");
        return fallback;
    }

    private static InvocationConfiguration? CreateOptionalInvocationConfig(TextWriter? output, TextWriter? error)
    {
        if (output is null && error is null)
        {
            return null;
        }

        InvocationConfiguration config = new()
        {
            EnableDefaultExceptionHandler = false,
        };

        if (output is not null)
        {
            config.Output = output;
        }

        if (error is not null)
        {
            config.Error = error;
        }

        return config;
    }

    private static bool IsVersionInvocation(ParseResult parseResult) =>
        parseResult.Action is not null
        && string.Equals(parseResult.Action.GetType().Name, "VersionOptionAction", StringComparison.Ordinal);

    private static Dictionary<string, string?> SnapshotProcessEnvironment()
    {
        Dictionary<string, string?> dict = new(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key)
            {
                dict[key] = entry.Value as string;
            }
        }

        return dict;
    }

    private static string? GetEnv(IReadOnlyDictionary<string, string?> env, string key) =>
        env.TryGetValue(key, out string? value) ? value : null;

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [LoggerMessage(EventId = 1001, Level = LogLevel.Critical, Message = "Startup configuration validation failed: {RedactedErrors}")]
    private static partial void LogStartupConfigurationFailure(ILogger logger, string redactedErrors);
}
