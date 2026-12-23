using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiMedical.Domain.Configuration;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Security;
using Azure.Core;
using Azure.Identity;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Inference;

#pragma warning disable MCPSDK001 // Scoped strictly to Microsoft.Copilot.SDK v2 multi-provider configuration adapter

/// <summary>
/// Maps validated <see cref="LlmInferenceOptions"/> and <see cref="CopilotHarnessOptions"/> into hardened
/// <see cref="CopilotClientOptions"/> (<see cref="CopilotClientMode.Empty"/>, <c>COPILOT_TELEMETRY_DISABLED=true</c>)
/// and <see cref="CreateSessionOptions"/> across <c>copilot</c>, <c>openai_compatible</c>, and <c>azure_foundry</c> backends.
/// </summary>
public sealed class SessionInferenceOptionsFactory
{
    /// <summary>
    /// Canonical Microsoft Entra ID OAuth 2.0 scope required for Azure AI Foundry and Azure OpenAI inference.
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Canonical Microsoft Entra ID OAuth2 resource scope URI for Azure AI Foundry (ADR-008 & ADR-010).")]
    public const string AzureAiFoundryEntraScope = "https://ai.azure.com/.default";

    /// <summary>
    /// Named provider identifier for the primary clinical/trainer specialist connection.
    /// </summary>
    public const string PrimaryProviderName = "primary";

    /// <summary>
    /// Named provider identifier for the independent cross-model <c>OnAgentStop</c> verifier connection.
    /// </summary>
    public const string VerifierProviderName = "verifier";

    /// <summary>
    /// Qualified model selection identifier for primary reasoning sessions on custom providers.
    /// </summary>
    public const string PrimaryReasoningSelectionId = "primary/reasoning";

    /// <summary>Session model identifier for fast conversational turns on the primary provider.</summary>
    public const string PrimaryDialogueSelectionId = "primary/dialogue";

    /// <summary>
    /// Qualified model selection identifier for multimodal/vision extraction sessions on custom providers.
    /// </summary>
    public const string PrimaryVisionSelectionId = "primary/vision";

    /// <summary>
    /// Qualified model selection identifier for independent cross-model entailment verifier sessions on custom providers.
    /// </summary>
    public const string VerifierEntailmentSelectionId = "verifier/entailment";

    private static readonly string[] _azureAiFoundryScopes = [AzureAiFoundryEntraScope];

    private static readonly FrozenSet<string> _allowedAmbientEnvironmentKeys = new[]
    {
        "HOME",
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "XDG_CONFIG_HOME",
        "XDG_DATA_HOME",
        "XDG_STATE_HOME",
        "PATH",
        "SYSTEMROOT",
        "WINDIR",
        "COMSPEC",
        "TEMP",
        "TMP",
        "TMPDIR",
        "SSL_CERT_FILE",
        "SSL_CERT_DIR",
        "HTTPS_PROXY",
        "HTTP_PROXY",
        "ALL_PROXY",
        "NO_PROXY",
        "COPILOT_GITHUB_TOKEN",
        "GH_TOKEN",
        "GITHUB_TOKEN",
        "GH_CONFIG_DIR",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] _gitHubTokenEnvVariableNames =
    [
        "COPILOT_GITHUB_TOKEN",
        "GH_TOKEN",
        "GITHUB_TOKEN",
    ];

    private readonly TokenCredential? _entraCredential;
    private readonly LlmPromptPiiScrubber _piiScrubber;

    /// <summary>
    /// Initializes a new instance of the <see cref="SessionInferenceOptionsFactory"/> class.
    /// </summary>
    /// <param name="entraCredential">
    /// Optional <see cref="TokenCredential"/> used when <see cref="LlmInferenceOptions.Auth"/> or <see cref="LlmInferenceOptions.VerifierAuth"/>
    /// is <see cref="InferenceAuthMode.EntraId"/>; lazily defaults to <see cref="DefaultAzureCredential"/> when omitted.
    /// </param>
    /// <param name="piiScrubber">Optional pre-inference civil PII scrubber applied to user-input and elicitation replies.</param>
    public SessionInferenceOptionsFactory(
        TokenCredential? entraCredential = null,
        LlmPromptPiiScrubber? piiScrubber = null)
    {
        _entraCredential = entraCredential;
        _piiScrubber = piiScrubber ?? new LlmPromptPiiScrubber();
    }

    /// <summary>
    /// Gets the sanitized environment variables injected into the <c>Microsoft.Copilot.SDK</c> runtime,
    /// preserving essential host OS, TLS, proxy, and Copilot/Azure auth variables while stripping <c>TELEGRAM__*</c> and <c>AIMED__*</c> secrets.
    /// </summary>
    public static IReadOnlyDictionary<string, string> SanitizedRuntimeEnvironment => BuildChildRuntimeEnvironment();

    /// <summary>
    /// Validates <paramref name="harnessOptions"/> and constructs a hardened <see cref="CopilotClientOptions"/>
    /// pinned to <see cref="CopilotClientMode.Empty"/>, telemetry disabled, writable <c>RuntimeStateDirectory</c> (<c>0700</c>),
    /// and an isolated empty working directory.
    /// </summary>
    /// <param name="harnessOptions">Harness isolation and inference configuration.</param>
    /// <param name="environmentOverride">Optional environment variable dictionary override for deterministic testing.</param>
    /// <returns>A configured <see cref="CopilotClientOptions"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="InferenceOptionsValidator"/> rejects the inference configuration.</exception>
    public static CopilotClientOptions CreateClientOptions(
        CopilotHarnessOptions harnessOptions,
        IReadOnlyDictionary<string, string?>? environmentOverride = null)
    {
        ArgumentNullException.ThrowIfNull(harnessOptions);
        ValidateJailDirectory(harnessOptions.EmptyJailDirectory, nameof(harnessOptions));
        EnsureValidInferenceOptions(harnessOptions.Inference);

        string runtimeStateDir = ResolveAndEnsureRuntimeStateDirectory(harnessOptions);
        string? gitHubToken = harnessOptions.Inference.Mode == LlmInferenceMode.Copilot
            ? ResolveGitHubToken(harnessOptions, environmentOverride)
            : null;

        ClientGitHubOptions gitHubOptions = BuildClientGitHubOptions(harnessOptions.Inference.Mode, gitHubToken);
        string effectiveBaseDirectory = ResolveEffectiveBaseDirectory(runtimeStateDir);
        IReadOnlyDictionary<string, string> childEnvironment = BuildChildRuntimeEnvironment(gitHubToken ?? harnessOptions.GitHubToken, environmentOverride);
        int idleSeconds = Math.Max(60, (int)Math.Ceiling(harnessOptions.SessionIdleTtl.TotalSeconds));
        RuntimeConnection runtime = BuildRuntimeConnection(harnessOptions, childEnvironment, effectiveBaseDirectory, idleSeconds);

        return new CopilotClientOptions
        {
            Mode = CopilotClientMode.Empty,
            Runtime = runtime,
            GitHub = gitHubOptions,
            Observability = new ClientObservabilityOptions
            {
                Telemetry = new TelemetryConfig
                {
                    CaptureContent = false,
                },
            },
        };
    }

    /// <summary>
    /// Resolves and ensures that the writable <c>copilot-runtime</c> state directory exists with <c>0700</c> permissions on Unix.
    /// </summary>
    /// <param name="harnessOptions">Harness options specifying <see cref="CopilotHarnessOptions.EmptyJailDirectory"/> and optional <see cref="CopilotHarnessOptions.RuntimeStateDirectory"/>.</param>
    /// <returns>The full path to the writable runtime state directory.</returns>
    public static string ResolveAndEnsureRuntimeStateDirectory(CopilotHarnessOptions harnessOptions)
    {
        ArgumentNullException.ThrowIfNull(harnessOptions);
        ValidateJailDirectory(harnessOptions.EmptyJailDirectory, nameof(harnessOptions));

        string resolvedPath = string.IsNullOrWhiteSpace(harnessOptions.RuntimeStateDirectory)
            ? Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(harnessOptions.EmptyJailDirectory)) ?? Path.GetTempPath(),
                "copilot-state")
            : Path.GetFullPath(harnessOptions.RuntimeStateDirectory.Trim());

        EnsureOwnerOnlyWritableDirectory(resolvedPath);
        return resolvedPath;
    }

    /// <summary>
    /// Constructs a deny-by-default, role-scoped <see cref="CreateSessionOptions"/> for an <see cref="AgentTurnRequest"/>.
    /// </summary>
    /// <param name="harnessOptions">Validated harness configuration.</param>
    /// <param name="request">Role-scoped turn request carrying scrubbed prompts, model slot, and closure-pinned tools.</param>
    /// <param name="sessionCancellationToken">Cancellation token bound to Entra ID bearer token callbacks.</param>
    /// <returns>A hardened <see cref="CreateSessionOptions"/> ready for <c>CopilotClient.CreateSessionAsync</c>.</returns>
    public CreateSessionOptions CreateSessionOptions(
        CopilotHarnessOptions harnessOptions,
        AgentTurnRequest request,
        CancellationToken sessionCancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(harnessOptions);
        ArgumentNullException.ThrowIfNull(request);
        ValidateJailDirectory(harnessOptions.EmptyJailDirectory, nameof(harnessOptions));

        LlmInferenceOptions inference = harnessOptions.Inference;
        InferenceValidationResult validation = EnsureValidInferenceOptions(inference);
        FrozenSet<string> allowedNames = request.AllowedTools.Select(static tool => tool.Name).ToFrozenSet(StringComparer.Ordinal);

        CreateSessionOptions options = CreateLockedDownSessionShell(harnessOptions, request);
        options.GitHub = BuildGitHubSessionOptions(inference.Mode);
        options.Inference = BuildSessionInferenceOptions(inference, validation, request.Role, request.AllowedTools.Count > 0, sessionCancellationToken);
        options.Permissions = BuildDenyByDefaultPermissions(allowedNames);
        options.Hooks = BuildPreToolUseGuardHooks(allowedNames, harnessOptions.MaxToolCallsPerTurn);
        options.Interaction = BuildInteractionOptions(
            request.ElicitationBridge,
            request.TargetLocale,
            _piiScrubber,
            request.KnownPatientNames,
            sessionCancellationToken);
        return options;
    }

    /// <summary>
    /// Converts <see cref="InferenceWireApi"/> into the canonical <c>Microsoft.Copilot.SDK</c> wire protocol string (<c>responses</c> or <c>completions</c>).
    /// </summary>
    /// <param name="wireApi">Configured wire API enum value.</param>
    /// <returns><c>responses</c> or <c>completions</c>.</returns>
    public static string ToWireApiValue(InferenceWireApi wireApi) =>
        wireApi switch
        {
            InferenceWireApi.Responses => "responses",
            InferenceWireApi.Completions => "completions",
            _ => throw new ArgumentOutOfRangeException(nameof(wireApi), wireApi, "Unsupported InferenceWireApi value."),
        };

    /// <summary>
    /// Resolves the active session <c>Model</c> string for a given <see cref="LlmInferenceOptions"/> and <see cref="AgentModelSlot"/>,
    /// returning <see langword="null"/> in <c>copilot</c> mode when the model is blank or <c>auto</c> so the SDK selects the account's default model.
    /// </summary>
    /// <param name="options">Validated LLM inference options.</param>
    /// <param name="slot">Target model slot.</param>
    /// <returns>Catalog model name (or <see langword="null"/> for <c>auto</c>) in <c>copilot</c> mode, or <c>primary/reasoning</c>, <c>primary/vision</c>, / <c>verifier/entailment</c> in custom provider modes.</returns>
    public static string? ResolveActiveModelIdentifier(LlmInferenceOptions options, AgentModelSlot slot)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Mode == LlmInferenceMode.Copilot)
        {
            return slot switch
            {
                AgentModelSlot.PrimaryReasoning => NormalizeCopilotModelIdentifier(options.Model),
                AgentModelSlot.PrimaryDialogue => NormalizeCopilotModelIdentifier(
                    string.IsNullOrWhiteSpace(options.DialogueModel) ? options.Model : options.DialogueModel),
                AgentModelSlot.PrimaryVision => string.IsNullOrWhiteSpace(options.ExtractionVisionModel)
                    ? NormalizeCopilotModelIdentifier(options.Model)
                    : NormalizeCopilotModelIdentifier(options.ExtractionVisionModel),
                AgentModelSlot.VerifierEntailment => NormalizeCopilotModelIdentifier(options.VerifierModel),
                _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unsupported AgentModelSlot."),
            };
        }

        return slot switch
        {
            AgentModelSlot.PrimaryReasoning => PrimaryReasoningSelectionId,
            AgentModelSlot.PrimaryDialogue => PrimaryDialogueSelectionId,
            AgentModelSlot.PrimaryVision => PrimaryVisionSelectionId,
            AgentModelSlot.VerifierEntailment => VerifierEntailmentSelectionId,
            _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unsupported AgentModelSlot."),
        };
    }

    private static string? NormalizeCopilotModelIdentifier(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            return null;
        }

        string trimmed = rawModel.Trim();
        return string.Equals(trimmed, "auto", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    private static InferenceValidationResult EnsureValidInferenceOptions(LlmInferenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        InferenceValidationResult validation = InferenceOptionsValidator.Validate(options);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                $"Invalid LlmInferenceOptions configuration: {string.Join(" ", validation.Errors)}");
        }

        return validation;
    }

    private static SessionGitHubOptions BuildGitHubSessionOptions(LlmInferenceMode mode) =>
        new()
        {
            Capi = new CapiSessionOptions
            {
                Enabled = mode == LlmInferenceMode.Copilot,
            },
            TelemetryEnabled = false,
            FetchManagedSettings = false,
            InteractiveUser = false,
        };

    private SessionInferenceOptions BuildSessionInferenceOptions(
        LlmInferenceOptions options,
        InferenceValidationResult validation,
        AgentRoleKind role,
        bool allowMultipleToolCalls,
        CancellationToken sessionCancellationToken)
    {
        string reasoningEffort = ResolveReasoningEffortForRole(options, role);
        if (options.Mode == LlmInferenceMode.Copilot)
        {
            return new SessionInferenceOptions
            {
                AllowMultipleToolCalls = allowMultipleToolCalls,
                ReasoningEffort = reasoningEffort,
            };
        }

        string primaryBaseUrl = options.BaseUrl!.Trim();
        string verifierBaseUrl = string.IsNullOrWhiteSpace(options.VerifierBaseUrl)
            ? primaryBaseUrl
            : options.VerifierBaseUrl.Trim();
        InferenceAuthMode verifierAuth = options.VerifierAuth ?? options.Auth;
        string? verifierApiKey = string.IsNullOrWhiteSpace(options.VerifierApiKey) ? options.ApiKey : options.VerifierApiKey;
        InferenceWireApi verifierWireApi = options.VerifierWireApi ?? options.WireApi;

        string primaryType = validation.PrimaryProviderType
            ?? InferenceOptionsValidator.ResolveProviderType(options.Mode, new Uri(primaryBaseUrl, UriKind.Absolute));
        string verifierType = validation.VerifierProviderType
            ?? InferenceOptionsValidator.ResolveProviderType(options.Mode, new Uri(verifierBaseUrl, UriKind.Absolute));

        NamedProviderConfig primaryProvider = BuildProviderConnection(
            name: PrimaryProviderName,
            providerType: primaryType,
            baseUrl: primaryBaseUrl,
            wireApi: options.WireApi,
            authMode: options.Auth,
            apiKey: options.ApiKey,
            azureApiVersion: options.AzureApiVersion,
            sessionCancellationToken: sessionCancellationToken);

        NamedProviderConfig verifierProvider = BuildProviderConnection(
            name: VerifierProviderName,
            providerType: verifierType,
            baseUrl: verifierBaseUrl,
            wireApi: verifierWireApi,
            authMode: verifierAuth,
            apiKey: verifierApiKey,
            azureApiVersion: options.AzureApiVersion,
            sessionCancellationToken: sessionCancellationToken);

        return new SessionInferenceOptions
        {
            AllowMultipleToolCalls = allowMultipleToolCalls,
            ReasoningEffort = reasoningEffort,
            DefaultProvider = PrimaryProviderName,
            Providers = [primaryProvider, verifierProvider],
            Models = BuildModelRegistry(options),
        };
    }

    private static string ResolveReasoningEffortForRole(LlmInferenceOptions options, AgentRoleKind role)
    {
        InferenceReasoningEffort effort = role switch
        {
            AgentRoleKind.ClinicalDialogue => options.DialogueReasoningEffort,
            AgentRoleKind.ClinicalConsultation or AgentRoleKind.ClinicalSynthesis => options.ClinicalReasoningEffort,
            _ => InferenceReasoningEffort.Low,
        };
        return effort switch
        {
            InferenceReasoningEffort.Low => "low",
            InferenceReasoningEffort.Medium => "medium",
            InferenceReasoningEffort.High => "high",
            _ => throw new ArgumentOutOfRangeException(nameof(options), effort, "Unsupported reasoning effort."),
        };
    }

    private NamedProviderConfig BuildProviderConnection(
        string name,
        string providerType,
        string baseUrl,
        InferenceWireApi wireApi,
        InferenceAuthMode authMode,
        string? apiKey,
        string? azureApiVersion,
        CancellationToken sessionCancellationToken)
    {
        AzureOptions? azureOptions = string.Equals(providerType, InferenceOptionsValidator.AzureProviderType, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(azureApiVersion)
            ? new AzureOptions { ApiVersion = azureApiVersion.Trim() }
            : null;

        return new NamedProviderConfig
        {
            Name = name,
            Type = providerType,
            BaseUrl = baseUrl,
            WireApi = ToWireApiValue(wireApi),
            Azure = azureOptions,
            ApiKey = authMode == InferenceAuthMode.ApiKey ? apiKey : null,
            BearerTokenProvider = authMode == InferenceAuthMode.EntraId
                ? args => AcquireEntraBearerTokenFailClosedAsync(args, sessionCancellationToken)
                : null,
        };
    }

    private async Task<string> AcquireEntraBearerTokenFailClosedAsync(
        ProviderTokenArgs args,
        CancellationToken sessionCancellationToken)
    {
        string providerLabel = string.IsNullOrWhiteSpace(args?.ProviderName) ? PrimaryProviderName : args.ProviderName;
        TokenCredential credential = _entraCredential ?? new DefaultAzureCredential();

        try
        {
            AccessToken token = await credential
                .GetTokenAsync(new TokenRequestContext(_azureAiFoundryScopes), sessionCancellationToken)
                .ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(token.Token))
            {
                throw new InvalidOperationException(
                    $"Microsoft Entra ID TokenCredential returned an empty access token for provider '{providerLabel}' on scope '{AzureAiFoundryEntraScope}'.");
            }

            return token.Token;
        }
        catch (OperationCanceledException) when (sessionCancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"Fail-closed Entra ID token acquisition failed for Azure AI Foundry provider '{providerLabel}' on scope '{AzureAiFoundryEntraScope}'. Static API-key fallback is forbidden.",
                ex);
        }
    }

    private static List<ProviderModelConfig> BuildModelRegistry(LlmInferenceOptions options) =>
    [
        new ProviderModelConfig
        {
            Id = "reasoning",
            Provider = PrimaryProviderName,
            WireModel = options.Model.Trim(),
        },
        new ProviderModelConfig
        {
            Id = "dialogue",
            Provider = PrimaryProviderName,
            WireModel = string.IsNullOrWhiteSpace(options.DialogueModel) ? options.Model.Trim() : options.DialogueModel.Trim(),
        },
        new ProviderModelConfig
        {
            Id = "vision",
            Provider = PrimaryProviderName,
            WireModel = string.IsNullOrWhiteSpace(options.ExtractionVisionModel)
                ? options.Model.Trim()
                : options.ExtractionVisionModel.Trim(),
        },
        new ProviderModelConfig
        {
            Id = "entailment",
            Provider = VerifierProviderName,
            WireModel = options.VerifierModel.Trim(),
        },
    ];

    private static SessionPermissionOptions BuildDenyByDefaultPermissions(FrozenSet<string> allowedToolNames) =>
        new()
        {
            Mode = PermissionMode.Manual,
            OnRequest = (request, _) =>
            {
                bool isCustomTool = string.Equals(request.Kind, "custom-tool", StringComparison.OrdinalIgnoreCase)
                    && allowedToolNames.Count > 0;

                Microsoft.Copilot.Rpc.PermissionDecision decision = isCustomTool
                    ? new Microsoft.Copilot.Rpc.PermissionDecisionApproveOnce { ApprovedInteractively = false }
                    : new Microsoft.Copilot.Rpc.PermissionDecisionReject
                    {
                        Feedback = $"Denied '{request.Kind}' by AiMedical CopilotClientMode.Empty zero-trust permission policy.",
                    };

                return Task.FromResult(decision);
            },
        };

    private static void ValidateJailDirectory(string emptyJailDirectory, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(emptyJailDirectory))
        {
            throw new ArgumentException("EmptyJailDirectory must not be null or whitespace.", parameterName);
        }
    }

    private static void EnsureOwnerOnlyWritableDirectory(string directoryPath)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = Directory.CreateDirectory(directoryPath);
            return;
        }

        const UnixFileMode ownerOnlyMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        _ = Directory.CreateDirectory(directoryPath, ownerOnlyMode);
        File.SetUnixFileMode(directoryPath, ownerOnlyMode);
    }

    private static string? ResolveGitHubToken(
        CopilotHarnessOptions harnessOptions,
        IReadOnlyDictionary<string, string?>? environmentOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(harnessOptions.GitHubToken))
        {
            return harnessOptions.GitHubToken.Trim();
        }

        foreach (string envName in _gitHubTokenEnvVariableNames)
        {
            string? value = ReadEnvVariable(envName, environmentOverride);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static string? ReadEnvVariable(
        string name,
        IReadOnlyDictionary<string, string?>? environmentOverride)
    {
        if (environmentOverride is null)
        {
            return Environment.GetEnvironmentVariable(name);
        }

        if (environmentOverride.TryGetValue(name, out string? direct))
        {
            return direct;
        }

        return environmentOverride
            .FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            .Value;
    }

    private static ClientGitHubOptions BuildClientGitHubOptions(LlmInferenceMode mode, string? gitHubToken)
    {
        if (mode != LlmInferenceMode.Copilot)
        {
            return new ClientGitHubOptions
            {
                UseLoggedInUser = false,
            };
        }

        if (!string.IsNullOrWhiteSpace(gitHubToken))
        {
            return new ClientGitHubOptions
            {
                Token = gitHubToken,
                UseLoggedInUser = false,
            };
        }

        return new ClientGitHubOptions
        {
            UseLoggedInUser = true,
        };
    }

    private static string ResolveEffectiveBaseDirectory(string runtimeStateDir) =>
        runtimeStateDir;

    private static FrozenDictionary<string, string> BuildChildRuntimeEnvironment(
        string? explicitGitHubToken = null,
        IReadOnlyDictionary<string, string?>? environmentOverride = null)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (environmentOverride is not null)
        {
            foreach (KeyValuePair<string, string?> entry in environmentOverride.Where(
                static entry => !string.IsNullOrWhiteSpace(entry.Key)
                    && entry.Value is not null
                    && IsAllowedAmbientEnvironmentVariable(entry.Key)))
            {
                env[entry.Key] = entry.Value!;
            }
        }
        else
        {
            System.Collections.IDictionary ambient = Environment.GetEnvironmentVariables();
            foreach (System.Collections.DictionaryEntry entry in ambient)
            {
                if (entry.Key is not string key
                    || string.IsNullOrWhiteSpace(key)
                    || entry.Value is not string val
                    || !IsAllowedAmbientEnvironmentVariable(key))
                {
                    continue;
                }

                env[key] = val;
            }
        }

        if (!string.IsNullOrWhiteSpace(explicitGitHubToken))
        {
            env["COPILOT_GITHUB_TOKEN"] = explicitGitHubToken.Trim();
        }

        env["COPILOT_TELEMETRY_DISABLED"] = "true";
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["NO_COLOR"] = "1";

        return env.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static bool IsAllowedAmbientEnvironmentVariable(string key)
    {
        if (key.StartsWith("TELEGRAM__", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("AIMED__", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("TELEGRAM_", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("AIMED_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return _allowedAmbientEnvironmentKeys.Contains(key)
            || key.StartsWith("AZURE_", StringComparison.OrdinalIgnoreCase);
    }

    private static RuntimeConnection BuildRuntimeConnection(
        CopilotHarnessOptions harnessOptions,
        IReadOnlyDictionary<string, string> childEnvironment,
        string? effectiveBaseDirectory,
        int idleSeconds) =>
        harnessOptions.Transport switch
        {
            CopilotTransportKind.LoopbackTcp => RuntimeConnection.ForSpawnedTcp(
                port: 0,
                connectionToken: RandomNumberGenerator.GetHexString(32, lowercase: true),
                path: null,
                args: null,
                environment: childEnvironment,
                workingDirectory: harnessOptions.EmptyJailDirectory,
                baseDirectory: effectiveBaseDirectory,
                sessionIdleTimeoutSeconds: idleSeconds),
            _ => RuntimeConnection.ForSpawnedStdio(
                path: null,
                args: null,
                environment: childEnvironment,
                workingDirectory: harnessOptions.EmptyJailDirectory,
                baseDirectory: effectiveBaseDirectory,
                sessionIdleTimeoutSeconds: idleSeconds),
        };

    private static CreateSessionOptions CreateLockedDownSessionShell(
        CopilotHarnessOptions harnessOptions,
        AgentTurnRequest request) =>
        new()
        {
            SessionId = request.SessionId,
            Name = request.Role.ToString(),
            Model = ResolveActiveModelIdentifier(harnessOptions.Inference, request.ModelSlot),
            WorkingDirectory = harnessOptions.EmptyJailDirectory,
            EnableConfigDiscovery = false,
            SystemMessage = new SystemMessageConfig
            {
                Mode = SystemMessageMode.Replace,
                Content = request.SystemInstructions,
            },
            Instructions = new CreateSessionInstructionOptions
            {
                SkipCustomInstructions = true,
                OnDemandDiscovery = false,
                RefreshCustomInstructions = false,
            },
            Git = new SessionGitOptions { EnableHostGitOperations = false, CoauthorEnabled = false },
            Skills = new SessionSkillOptions { Enabled = false },
            Agents = new SessionAgentOptions { LocalDiscoveryOnly = true, IncludedBuiltInAgents = [] },
            Mcp = new SessionMcpOptions { Servers = new Dictionary<string, McpServerConfig>(StringComparer.Ordinal) },
            Tools = new SessionToolOptions
            {
                Definitions = request.AllowedTools.Cast<AIFunctionDeclaration>().ToList(),
                AvailableTools = request.AllowedTools.Select(static tool => tool.Name).ToList(),
                ManageScheduleEnabled = false,
            },
        };

    private static SessionHookOptions BuildPreToolUseGuardHooks(FrozenSet<string> allowedToolNames, int maxToolCalls)
    {
        int invocationCount = 0;
        return new SessionHookOptions
        {
            EnableRepositoryHooks = false,
            Handlers = new SessionHooks
            {
                OnPreToolUse = (input, _) =>
                {
                    int current = Interlocked.Increment(ref invocationCount);
                    if (current > maxToolCalls)
                    {
                        return Task.FromResult<PreToolUseHookOutput?>(new PreToolUseHookOutput
                        {
                            PermissionDecision = "deny",
                            PermissionDecisionReason = "Per-turn custom tool invocation budget exceeded.",
                        });
                    }

                    if (string.IsNullOrWhiteSpace(input.ToolName) || !allowedToolNames.Contains(input.ToolName))
                    {
                        return Task.FromResult<PreToolUseHookOutput?>(new PreToolUseHookOutput
                        {
                            PermissionDecision = "deny",
                            PermissionDecisionReason = $"Tool '{input.ToolName}' is not in the role's explicit allowlist.",
                        });
                    }

                    return Task.FromResult<PreToolUseHookOutput?>(new PreToolUseHookOutput
                    {
                        PermissionDecision = "allow",
                    });
                },
            },
        };
    }

    private static SessionInteractionOptions BuildInteractionOptions(
        IElicitationBridge? elicitationBridge,
        string targetLocale,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct) =>
        new()
        {
            AskUserVariant = AskUserVariant.Elicitation,
            OnUserInputRequest = (req, _) => HandleUserInputRequestAsync(elicitationBridge, req, targetLocale, piiScrubber, knownPatientNames, ct),
            OnElicitationRequest = ctx => HandleElicitationRequestAsync(elicitationBridge, ctx, targetLocale, piiScrubber, knownPatientNames, ct),
        };

    private static async Task<UserInputResponse> HandleUserInputRequestAsync(
        IElicitationBridge? elicitationBridge,
        UserInputRequest req,
        string targetLocale,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct)
    {
        if (elicitationBridge is null)
        {
            return new UserInputResponse { Answer = string.Empty, WasFreeform = false };
        }

        var prompt = new ElicitationPromptDto(
            QuestionLocalized: req.Question ?? string.Empty,
            SuggestedChoices: req.Choices?.ToArray() ?? [],
            AllowFreeform: req.AllowFreeform ?? true,
            TargetLocale: targetLocale);

        ElicitationResponseDto? reply = await elicitationBridge.RequestClarificationAsync(prompt, ct).ConfigureAwait(false);
        string scrubbedAnswer = string.IsNullOrEmpty(reply?.AnswerText)
            ? string.Empty
            : piiScrubber.Scrub(reply.AnswerText, knownPatientNames);

        return new UserInputResponse
        {
            Answer = scrubbedAnswer,
            WasFreeform = reply?.Answered ?? false,
        };
    }

    private static async Task<ElicitationResult> HandleElicitationRequestAsync(
        IElicitationBridge? elicitationBridge,
        ElicitationContext context,
        string targetLocale,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct)
    {
        if (elicitationBridge is null)
        {
            return new ElicitationResult { Action = Microsoft.Copilot.Rpc.UIElicitationResponseAction.Decline };
        }

        var prompt = new ElicitationPromptDto(
            QuestionLocalized: context.Message ?? string.Empty,
            SuggestedChoices: [],
            AllowFreeform: true,
            TargetLocale: targetLocale);

        ElicitationResponseDto? reply = await elicitationBridge.RequestClarificationAsync(prompt, ct).ConfigureAwait(false);
        if (reply is null || reply.DeclinedOrCancelled || !reply.Answered)
        {
            return new ElicitationResult
            {
                Action = reply?.DeclinedOrCancelled == true
                    ? Microsoft.Copilot.Rpc.UIElicitationResponseAction.Cancel
                    : Microsoft.Copilot.Rpc.UIElicitationResponseAction.Decline,
            };
        }

        return new ElicitationResult
        {
            Action = Microsoft.Copilot.Rpc.UIElicitationResponseAction.Accept,
            Content = BuildScrubbedElicitationContent(reply, context, piiScrubber, knownPatientNames),
        };
    }

    private static Dictionary<string, object> BuildScrubbedElicitationContent(
        ElicitationResponseDto reply,
        ElicitationContext context,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlyCollection<string>? knownPatientNames)
    {
        var content = new Dictionary<string, object>(StringComparer.Ordinal);
        string rawAnswer = reply.AnswerText ?? string.Empty;
        string trimmed = rawAnswer.Trim();

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            string scrubbedJson = piiScrubber.ScrubJsonPreservingStructure(rawAnswer, knownPatientNames);
            content["response"] = scrubbedJson;
            PopulateRequestedSchemaFieldsFromJson(scrubbedJson, context.RequestedSchema, content);
        }
        else
        {
            content["response"] = piiScrubber.Scrub(rawAnswer, knownPatientNames);
        }

        if (reply.StructuredFields is not null)
        {
            foreach (KeyValuePair<string, object?> kv in reply.StructuredFields)
            {
                string safeKey = piiScrubber.Scrub(kv.Key, knownPatientNames);
                object? scrubbedVal = ScrubStructuredElicitationValue(kv.Value, piiScrubber, knownPatientNames);
                if (scrubbedVal is not null)
                {
                    content[safeKey] = scrubbedVal;
                }
            }
        }

        return content;
    }

    private static void PopulateRequestedSchemaFieldsFromJson(
        string scrubbedJson,
        ElicitationSchema? schema,
        Dictionary<string, object> target)
    {
        if (schema?.Properties is not { Count: > 0 })
        {
            return;
        }

        try
        {
            if (JsonNode.Parse(scrubbedJson) is not JsonObject jsonObj)
            {
                return;
            }

            foreach (string propName in schema.Properties.Keys)
            {
                if (jsonObj.TryGetPropertyValue(propName, out JsonNode? propNode)
                    && ConvertScrubbedJsonNode(propNode) is object converted)
                {
                    target[propName] = converted;
                }
            }
        }
        catch (JsonException)
        {
            // Already scrubbed in target["response"].
        }
    }

    private static object? ConvertScrubbedJsonNode(JsonNode? node) =>
        node switch
        {
            null => null,
            JsonValue val when val.TryGetValue<string>(out string? s) => s,
            JsonValue val when val.TryGetValue<bool>(out bool b) => b,
            JsonValue val when val.TryGetValue<long>(out long l) => l,
            JsonValue val when val.TryGetValue<decimal>(out decimal d) => d,
            JsonValue val when val.TryGetValue<double>(out double dbl) => dbl,
            JsonArray arr => arr.Select(ConvertScrubbedJsonNode).Where(static x => x is not null).ToArray(),
            JsonObject obj => obj.ToDictionary(
                static kv => kv.Key,
                static kv => ConvertScrubbedJsonNode(kv.Value) ?? string.Empty,
                StringComparer.Ordinal),
            _ => node.ToJsonString(),
        };

    private static object? ScrubStructuredElicitationValue(
        object? rawValue,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlyCollection<string>? knownPatientNames)
    {
        switch (rawValue)
        {
            case null:
                return null;
            case string text:
                return piiScrubber.Scrub(text, knownPatientNames);
            case JsonElement jsonElement:
                return ScrubJsonElementValue(jsonElement, piiScrubber, knownPatientNames);
            case JsonNode jsonNode:
                return ConvertScrubbedJsonNode(JsonNode.Parse(piiScrubber.ScrubJsonPreservingStructure(jsonNode.ToJsonString(), knownPatientNames)));
            case IEnumerable<KeyValuePair<string, object?>> objPairs:
                {
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, object?> pair in objPairs)
                    {
                        string key = piiScrubber.Scrub(pair.Key, knownPatientNames);
                        object? scrubbed = ScrubStructuredElicitationValue(pair.Value, piiScrubber, knownPatientNames);
                        if (scrubbed is not null)
                        {
                            dict[key] = scrubbed;
                        }
                    }

                    return dict;
                }

            case IEnumerable<KeyValuePair<string, string>> stringPairs:
                {
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, string> pair in stringPairs)
                    {
                        dict[piiScrubber.Scrub(pair.Key, knownPatientNames)] = piiScrubber.Scrub(pair.Value, knownPatientNames);
                    }

                    return dict;
                }

            case IEnumerable<string> strings:
                return strings.Select(s => piiScrubber.Scrub(s, knownPatientNames)).ToArray();
            case System.Collections.IEnumerable sequence:
                {
                    var items = new List<object>();
                    foreach (object? item in sequence)
                    {
                        object? scrubbed = ScrubStructuredElicitationValue(item, piiScrubber, knownPatientNames);
                        if (scrubbed is not null)
                        {
                            items.Add(scrubbed);
                        }
                    }

                    return items.ToArray();
                }

            default:
                return rawValue;
        }
    }

    private static object? ScrubJsonElementValue(
        JsonElement element,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlyCollection<string>? knownPatientNames) =>
        element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => piiScrubber.Scrub(element.GetString(), knownPatientNames),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when element.TryGetInt64(out long l) => l,
            JsonValueKind.Number when element.TryGetDecimal(out decimal d) => d,
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.Array => element
                .EnumerateArray()
                .Select(item => ScrubJsonElementValue(item, piiScrubber, knownPatientNames))
                .Where(static x => x is not null)
                .ToArray(),
            JsonValueKind.Object => element
                .EnumerateObject()
                .ToDictionary(
                    prop => piiScrubber.Scrub(prop.Name, knownPatientNames),
                    prop => ScrubJsonElementValue(prop.Value, piiScrubber, knownPatientNames) ?? string.Empty,
                    StringComparer.Ordinal),
            _ => piiScrubber.Scrub(element.GetRawText(), knownPatientNames),
        };
}

#pragma warning restore MCPSDK001
