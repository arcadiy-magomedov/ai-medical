using System.CommandLine;
using System.CommandLine.Help;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Azure.Core;
using Microsoft.Data.Sqlite;

namespace AiMedical.Cli;

/// <summary>
/// Testable in-process command-line application entry point for the <c>aimed</c> (<c>AiMedical.Cli</c>) operator CLI.
/// </summary>
internal static class CliApplication
{
    /// <summary>
    /// Executes the <c>aimed</c> CLI grammar in-process against injected streams, environment variables, clock,
    /// and optional HTTP / Microsoft Entra ID credential test doubles, returning a deterministic <see cref="CliExitCode"/> value (<c>0..7</c>).
    /// </summary>
    /// <param name="args">Command-line token array.</param>
    /// <param name="stdout">Standard output writer receiving human tables or single-line <c>--json</c> envelopes.</param>
    /// <param name="stderr">Standard error writer receiving redacted human diagnostic errors.</param>
    /// <param name="environment">Environment variable map supplying <c>AIMED__*</c>, <c>TELEGRAM__*</c>, and <c>COPILOT_TELEMETRY_DISABLED</c>.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="httpHandler">Optional <see cref="HttpMessageHandler"/> override for offline/in-memory <c>aimed doctor</c> probes.</param>
    /// <param name="tokenCredentialOverride">Optional <see cref="TokenCredential"/> override for <c>aimed doctor</c> Entra ID verification.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Process exit code matching <see cref="CliExitCode"/> (<c>0..7</c>).</returns>
    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Canonical testable CLI entry point accepting streams, environment, clock, HTTP handler, Entra ID credential override, and cancellation token.")]
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Top-level CLI boundary converts unhandled exceptions into deterministic exit code 1 with secret redaction.")]
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        IReadOnlyDictionary<string, string?> environment,
        TimeProvider timeProvider,
        HttpMessageHandler? httpHandler = null,
        TokenCredential? tokenCredentialOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);

        CliSecretRedactor redactor = new(environment);
        bool rawJsonFlagRequested = ContainsJsonOptionToken(args);

        try
        {
            (RootCommand rootCommand, Option<bool> jsonOption) = BuildCommandTree(
                stdout,
                stderr,
                environment,
                timeProvider,
                httpHandler,
                tokenCredentialOverride,
                redactor);
            return await ParseAndExecuteAsync(rootCommand, jsonOption, args, stdout, stderr, rawJsonFlagRequested, redactor, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CliCommandException ex)
        {
            WriteError(stdout, stderr, rawJsonFlagRequested, redactor, ex.ExitCode, ex.Message);
            return (int)ex.ExitCode;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            WriteError(stdout, stderr, rawJsonFlagRequested, redactor, CliExitCode.StorageFailure, ex.Message);
            return (int)CliExitCode.StorageFailure;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            WriteError(stdout, stderr, rawJsonFlagRequested, redactor, CliExitCode.UnexpectedError, "Operation was cancelled.");
            return (int)CliExitCode.UnexpectedError;
        }
        catch (Exception ex)
        {
            WriteError(stdout, stderr, rawJsonFlagRequested, redactor, CliExitCode.UnexpectedError, ex.Message);
            return (int)CliExitCode.UnexpectedError;
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal CLI parse/invoke helper forwarding streams, parse state, and redactor.")]
    private static async Task<int> ParseAndExecuteAsync(
        RootCommand rootCommand,
        Option<bool> jsonOption,
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        bool rawJsonFlagRequested,
        CliSecretRedactor redactor,
        CancellationToken cancellationToken)
    {
        ParseResult parseResult = rootCommand.Parse(args);
        bool jsonOutput = rawJsonFlagRequested || parseResult.GetValue(jsonOption);
        InvocationConfiguration invocationConfig = new()
        {
            Output = stdout,
            Error = stderr,
            EnableDefaultExceptionHandler = false,
        };

        if (parseResult.Action is HelpAction || IsVersionInvocation(parseResult))
        {
            return await parseResult.InvokeAsync(invocationConfig, cancellationToken).ConfigureAwait(false);
        }

        if (parseResult.Errors.Count > 0)
        {
            string joinedErrors = string.Join(" ", parseResult.Errors.Select(static err => err.Message));
            WriteError(stdout, stderr, jsonOutput, redactor, CliExitCode.InvalidUsage, joinedErrors);
            return (int)CliExitCode.InvalidUsage;
        }

        return await parseResult.InvokeAsync(invocationConfig, cancellationToken).ConfigureAwait(false);
    }

    private static (RootCommand Root, Option<bool> JsonOption) BuildCommandTree(
        TextWriter stdout,
        TextWriter stderr,
        IReadOnlyDictionary<string, string?> environment,
        TimeProvider timeProvider,
        HttpMessageHandler? httpHandler,
        TokenCredential? tokenCredentialOverride,
        CliSecretRedactor redactor)
    {
        Option<string?> dataRootOption = new("--data-root")
        {
            Description = "Override AIMED__DATAROOT for this invocation",
            HelpName = "path",
            Recursive = true,
        };

        Option<string?> botUsernameOption = new("--bot-username")
        {
            Description = "Override TELEGRAM__BOTUSERNAME (without '@')",
            HelpName = "username",
            Recursive = true,
        };

        Option<bool> jsonOption = new("--json")
        {
            Description = "Emit single-line structured JSON to stdout instead of human tables",
            Recursive = true,
        };

        RootCommand rootCommand = new("Offline operator CLI for provisioning SQLCipher user vaults and single-use Telegram onboarding invites.");
        rootCommand.Options.Add(dataRootOption);
        rootCommand.Options.Add(botUsernameOption);
        rootCommand.Options.Add(jsonOption);
        rootCommand.SetAction((Action<ParseResult>)(static _ => throw new CliCommandException(
            CliExitCode.InvalidUsage,
            "A command is required ('user', 'invite', or 'doctor'). Run 'aimed --help' for usage.")));

        CliInvocationContext CreateContext(ParseResult parseResult) =>
            new(
                Stdout: stdout,
                Stderr: stderr,
                Environment: environment,
                TimeProvider: timeProvider,
                HttpHandler: httpHandler,
                TokenCredentialOverride: tokenCredentialOverride,
                Redactor: redactor,
                CliDataRoot: parseResult.GetValue(dataRootOption),
                CliDataRootExplicit: parseResult.GetResult(dataRootOption) is not null,
                CliBotUsername: parseResult.GetValue(botUsernameOption),
                CliBotUsernameExplicit: parseResult.GetResult(botUsernameOption) is not null,
                JsonOutput: parseResult.GetValue(jsonOption));

        rootCommand.Subcommands.Add(BuildUserCommand(CreateContext));
        rootCommand.Subcommands.Add(BuildInviteCommand(CreateContext));
        rootCommand.Subcommands.Add(BuildDoctorCommand(CreateContext));
        rootCommand.Subcommands.Add(BuildVocabularyCommand(CreateContext));
        rootCommand.Subcommands.Add(BuildRecodeCommand(CreateContext));
        rootCommand.Subcommands.Add(BuildTelemetryCommand(CreateContext));

        return (rootCommand, jsonOption);
    }

    private static Command BuildTelemetryCommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Command telemetryCommand = new("telemetry", "Inspect strictly PHI-free operational and clinical quality telemetry from control.db.");
        telemetryCommand.SetAction((Action<ParseResult>)(static _ => throw new CliCommandException(
            CliExitCode.InvalidUsage,
            "Missing subcommand for 'telemetry' (expected 'summary').")));

        Option<int> hoursOption = new("--hours")
        {
            Description = "Lookback window in hours (1..8760, default 24)",
            HelpName = "int",
            DefaultValueFactory = static _ => 24,
        };

        Command summaryCmd = new(
            "summary",
            "Summarize p50/p95 latencies, ingestion routes, first-pass approval, revision recovery, fallback rates, defect codes, and tool reliability");
        summaryCmd.Options.Add(hoursOption);
        summaryCmd.SetAction((parseResult, ct) =>
            CliTelemetryCommands.ExecuteTelemetrySummaryAsync(
                parseResult.GetValue(hoursOption),
                contextFactory(parseResult),
                ct));
        telemetryCommand.Subcommands.Add(summaryCmd);
        return telemetryCommand;
    }

    private static Command BuildVocabularyCommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Command vocabCommand = new("vocabulary", "Inspect and verify embedded LOINC 2.83, UCUM 2.2, ICPC-3, and molar-mass bundles.");
        vocabCommand.SetAction((Action<ParseResult>)(static _ => throw new CliCommandException(
            CliExitCode.InvalidUsage,
            "Missing subcommand for 'vocabulary' (expected 'verify').")));

        Command verifyCmd = new("verify", "Verify UCUM 2.2 SHA-256 integrity, terminology indexes, and cross-unit series unification");
        verifyCmd.SetAction((parseResult, ct) => CliVocabularyCommands.ExecuteVocabularyVerifyAsync(contextFactory(parseResult), ct));
        vocabCommand.Subcommands.Add(verifyCmd);
        return vocabCommand;
    }

    private static Command BuildRecodeCommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Command recodeCmd = new("recode", "Replay StandardizationEngine across stored observations in all user vaults");
        recodeCmd.SetAction((parseResult, ct) => CliVocabularyCommands.ExecuteRecodeVaultsAsync(contextFactory(parseResult), ct));
        return recodeCmd;
    }

    private static Command BuildUserCommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Command userCommand = new("user", "Provision, list, and revoke user accounts and isolated medical vaults.");
        userCommand.SetAction((Action<ParseResult>)(static _ => throw new CliCommandException(
            CliExitCode.InvalidUsage,
            "Missing subcommand for 'user' (expected 'create', 'list', or 'revoke').")));

        userCommand.Subcommands.Add(BuildUserCreateSubcommand(contextFactory));
        userCommand.Subcommands.Add(BuildUserListSubcommand(contextFactory));
        userCommand.Subcommands.Add(BuildUserRevokeSubcommand(contextFactory));
        return userCommand;
    }

    private static Command BuildUserCreateSubcommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Option<string> displayNameOption = new("--display-name")
        {
            Description = "Operator-assigned display name (1..64 characters)",
            HelpName = "name",
            Required = true,
        };

        Option<int?> createTtlOption = new("--ttl-minutes")
        {
            Description = "Single-use invite expiration window in minutes (5..1440, default 30)",
            HelpName = "int",
        };

        Command createCommand = new("create", "Provision an isolated user directory, SQLCipher medical.db schema, and single-use invite");
        createCommand.Options.Add(displayNameOption);
        createCommand.Options.Add(createTtlOption);
        createCommand.SetAction((parseResult, ct) =>
            CliProvisioningCommands.ExecuteUserCreateAsync(
                parseResult.GetValue(displayNameOption),
                parseResult.GetValue(createTtlOption),
                contextFactory(parseResult),
                ct));
        return createCommand;
    }

    private static Command BuildUserListSubcommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Option<string?> statusOption = new("--status")
        {
            Description = "Filter accounts by status (pending_onboarding|active|suspended|revoked)",
            HelpName = "pending_onboarding|active|suspended|revoked",
        };

        Command listCommand = new("list", "List provisioned user accounts and their lifecycle/binding status");
        listCommand.Options.Add(statusOption);
        listCommand.SetAction((parseResult, ct) =>
            CliProvisioningCommands.ExecuteUserListAsync(
                parseResult.GetValue(statusOption),
                contextFactory(parseResult),
                ct));
        return listCommand;
    }

    private static Command BuildUserRevokeSubcommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Option<string> revokeUserIdOption = new("--user-id")
        {
            Description = "Target 36-character lowercase UUID user identifier",
            HelpName = "uuid",
            Required = true,
        };

        Option<string?> reasonOption = new("--reason")
        {
            Description = "Non-PHI administrative revocation reason",
            HelpName = "text",
        };

        Option<bool> purgeVaultOption = new("--purge-vault")
        {
            Description = "Cryptographically erase vault KDF salt and delete encrypted medical.db and blobs",
        };

        Command revokeCommand = new("revoke", "Revoke Telegram allowlist access and invalidate active sessions/invites");
        revokeCommand.Options.Add(revokeUserIdOption);
        revokeCommand.Options.Add(reasonOption);
        revokeCommand.Options.Add(purgeVaultOption);
        revokeCommand.SetAction((parseResult, ct) =>
            CliProvisioningCommands.ExecuteUserRevokeAsync(
                parseResult.GetValue(revokeUserIdOption),
                parseResult.GetValue(reasonOption),
                parseResult.GetValue(purgeVaultOption),
                contextFactory(parseResult),
                ct));
        return revokeCommand;
    }

    private static Command BuildInviteCommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Command inviteCommand = new("invite", "Manage single-use Telegram deep-link onboarding invites.");
        inviteCommand.SetAction((Action<ParseResult>)(static _ => throw new CliCommandException(
            CliExitCode.InvalidUsage,
            "Missing subcommand for 'invite' (expected 'regenerate').")));

        Option<string> userIdOption = new("--user-id")
        {
            Description = "Target 36-character lowercase UUID user identifier",
            HelpName = "uuid",
            Required = true,
        };

        Option<int?> ttlOption = new("--ttl-minutes")
        {
            Description = "Single-use invite expiration window in minutes (5..1440, default 30)",
            HelpName = "int",
        };

        Option<bool> rebindOption = new("--rebind")
        {
            Description = "Deactivate existing Telegram binding and reset account to pending_onboarding",
        };

        Command regenerateCommand = new("regenerate", "Invalidate unconsumed invites and issue a fresh single-use onboarding link");
        regenerateCommand.Options.Add(userIdOption);
        regenerateCommand.Options.Add(ttlOption);
        regenerateCommand.Options.Add(rebindOption);
        regenerateCommand.SetAction((parseResult, ct) =>
            CliProvisioningCommands.ExecuteInviteRegenerateAsync(
                parseResult.GetValue(userIdOption),
                parseResult.GetValue(ttlOption),
                parseResult.GetValue(rebindOption),
                contextFactory(parseResult),
                ct));

        inviteCommand.Subcommands.Add(regenerateCommand);
        return inviteCommand;
    }

    private static Command BuildDoctorCommand(Func<ParseResult, CliInvocationContext> contextFactory)
    {
        Option<bool> offlineOption = new("--offline")
        {
            Description = "Skip outbound Entra ID, LLM endpoint, and Telegram Bot API network probes",
        };

        Command doctorCommand = new(
            "doctor",
            "Validate environment, SQLCipher DB integrity, vault ACLs, Copilot SDK, inference backend, and Bot API");
        doctorCommand.Options.Add(offlineOption);
        doctorCommand.SetAction((parseResult, ct) =>
            CliDoctorRunner.ExecuteAsync(
                parseResult.GetValue(offlineOption),
                contextFactory(parseResult),
                ct));
        return doctorCommand;
    }

    private static bool IsVersionInvocation(ParseResult parseResult) =>
        parseResult.RootCommandResult.Command.Options.Any(option => option is VersionOption && parseResult.GetResult(option) is not null);

    private static bool ContainsJsonOptionToken(string[] args)
    {
        foreach (string token in args)
        {
            if (string.Equals(token, "--", StringComparison.Ordinal))
            {
                break;
            }

            if (string.Equals(token, "--json", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void WriteError(
        TextWriter stdout,
        TextWriter stderr,
        bool jsonOutput,
        CliSecretRedactor redactor,
        CliExitCode exitCode,
        string rawMessage)
    {
        string sanitizedMessage = redactor.Redact(rawMessage);
        if (jsonOutput)
        {
            CliWireContracts.CliErrorEnvelopeDto envelope = new(
                Ok: false,
                Error: new CliWireContracts.CliErrorDetailDto(
                    Code: exitCode.ToErrorCode(),
                    ExitCode: (int)exitCode,
                    Message: sanitizedMessage));
            stdout.WriteLine(JsonSerializer.Serialize(envelope, CliJsonContext.Default.CliErrorEnvelopeDto));
            return;
        }

        stderr.WriteLine($"error ({exitCode.ToErrorCode()}): {sanitizedMessage}");
    }
}
