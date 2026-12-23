using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Domain.Configuration;

/// <summary>
/// Deterministically validates <see cref="LlmInferenceOptions"/> against ADR-008 and ADR-010 security, TLS, loopback, authentication, and Azure AI Foundry routing rules.
/// </summary>
public static class InferenceOptionsValidator
{
    /// <summary>
    /// Provider type identifier for OpenAI-compatible and Foundry <c>/openai/v1</c> or <c>/models</c> routes.
    /// </summary>
    public const string OpenAiProviderType = "openai";

    /// <summary>
    /// Provider type identifier for native Azure OpenAI resource roots and Foundry <c>/api/projects/&lt;project&gt;</c> routes.
    /// </summary>
    public const string AzureProviderType = "azure";

    /// <summary>
    /// Validates the supplied <see cref="LlmInferenceOptions"/> without making network calls or exposing secret material.
    /// </summary>
    /// <param name="options">The options instance to validate.</param>
    /// <returns>An <see cref="InferenceValidationResult"/> describing validity, errors, and resolved provider types.</returns>
    public static InferenceValidationResult Validate(LlmInferenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        ValidateModelNames(options, errors);

        if (options.Mode == LlmInferenceMode.Copilot)
        {
            return ValidateCopilotMode(options, errors);
        }

        return ValidateCustomBackendMode(options, errors);
    }

    /// <summary>
    /// Determines whether an absolute <see cref="Uri"/> targets a verified loopback host (<c>127.0.0.1</c>, <c>::1</c>, or <c>localhost</c>).
    /// </summary>
    /// <param name="endpointUri">The absolute URI to inspect.</param>
    /// <returns><see langword="true"/> if <paramref name="endpointUri"/> targets <c>127.0.0.1</c>, <c>::1</c>, or <c>localhost</c>; otherwise, <see langword="false"/>.</returns>
    public static bool IsVerifiedLoopbackHost(Uri endpointUri)
    {
        ArgumentNullException.ThrowIfNull(endpointUri);
        string host = endpointUri.DnsSafeHost;

        return string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(host, "::1", StringComparison.Ordinal)
            || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the <c>NamedProviderConfig.Type</c> (<c>openai</c> vs <c>azure</c>) for an endpoint URL under the specified <see cref="LlmInferenceMode"/>.
    /// </summary>
    /// <param name="mode">The configured inference backend mode.</param>
    /// <param name="baseUrl">The absolute endpoint URL string.</param>
    /// <returns><c>openai</c> or <c>azure</c> per ADR-008 and ADR-010 routing rules.</returns>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Accepts raw configuration endpoint URL strings directly alongside the Uri overload.")]
    [SuppressMessage("Major Code Smell", "S3994:URI Parameters should not be strings", Justification = "Accepts raw configuration endpoint URL strings directly alongside the Uri overload.")]
    public static string ResolveProviderType(LlmInferenceMode mode, string baseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? endpointUri))
        {
            throw new ArgumentException("Endpoint URL must be a valid absolute URI.", nameof(baseUrl));
        }

        return ResolveProviderType(mode, endpointUri);
    }

    /// <summary>
    /// Resolves the <c>NamedProviderConfig.Type</c> (<c>openai</c> vs <c>azure</c>) for a validated <see cref="Uri"/> under the specified <see cref="LlmInferenceMode"/>.
    /// </summary>
    /// <param name="mode">The configured inference backend mode.</param>
    /// <param name="endpointUri">The validated absolute endpoint URI.</param>
    /// <returns><c>openai</c> or <c>azure</c> per ADR-008 and ADR-010 routing rules.</returns>
    public static string ResolveProviderType(LlmInferenceMode mode, Uri endpointUri)
    {
        ArgumentNullException.ThrowIfNull(endpointUri);

        return mode switch
        {
            LlmInferenceMode.OpenAiCompatible => OpenAiProviderType,
            LlmInferenceMode.AzureFoundry => ResolveAzureFoundryProviderType(endpointUri),
            LlmInferenceMode.Copilot => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Copilot mode uses GitHub CAPI rather than a custom provider type."),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported LlmInferenceMode value."),
        };
    }

    private static void ValidateModelNames(LlmInferenceOptions options, List<string> errors)
    {
        bool isCopilotMode = options.Mode == LlmInferenceMode.Copilot;
        bool modelAutoOrBlank = IsAutoOrBlankModel(options.Model);
        bool verifierAutoOrBlank = IsAutoOrBlankModel(options.VerifierModel);

        if (!string.IsNullOrWhiteSpace(options.DialogueModel))
        {
            if (!isCopilotMode && IsAutoOrBlankModel(options.DialogueModel))
            {
                errors.Add("AIMED__INFERENCE__DIALOGUEMODEL cannot be 'auto' when Mode is not 'copilot'.");
            }

            if (!verifierAutoOrBlank && string.Equals(options.DialogueModel.Trim(), options.VerifierModel.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("DialogueModel and VerifierModel must be distinct to prevent self-grading.");
            }
        }

        if (!isCopilotMode)
        {
            if (string.IsNullOrWhiteSpace(options.Model))
            {
                errors.Add("AIMED__INFERENCE__MODEL must not be empty.");
            }
            else if (modelAutoOrBlank)
            {
                errors.Add("AIMED__INFERENCE__MODEL cannot be 'auto' when Mode is not 'copilot'.");
            }

            if (string.IsNullOrWhiteSpace(options.VerifierModel))
            {
                errors.Add("AIMED__INFERENCE__VERIFIERMODEL must not be empty.");
            }
            else if (verifierAutoOrBlank)
            {
                errors.Add("AIMED__INFERENCE__VERIFIERMODEL cannot be 'auto' when Mode is not 'copilot'.");
            }
        }

        if (!modelAutoOrBlank
            && !verifierAutoOrBlank
            && string.Equals(options.Model.Trim(), options.VerifierModel.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Primary Model and VerifierModel must be distinct so OnAgentStop verification never self-grades with identical model weights.");
        }
    }

    private static bool IsAutoOrBlankModel(string? model) =>
        string.IsNullOrWhiteSpace(model)
        || string.Equals(model.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

    private static InferenceValidationResult ValidateCopilotMode(LlmInferenceOptions options, List<string> errors)
    {
        if (options.Auth != InferenceAuthMode.None)
        {
            errors.Add("Copilot inference mode requires Auth = 'none' because authentication is managed by the Copilot subscription channel.");
        }

        if (!string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            _ = TryValidateEndpoint(options.BaseUrl, options.AllowLoopbackHttp, "BaseUrl", errors, out _, out _);
        }

        return new InferenceValidationResult(
            IsValid: errors.Count == 0,
            Errors: errors,
            PrimaryProviderType: null,
            VerifierProviderType: null,
            PrimaryUsesLoopbackHttp: false,
            VerifierUsesLoopbackHttp: false);
    }

    private static InferenceValidationResult ValidateCustomBackendMode(LlmInferenceOptions options, List<string> errors)
    {
        string? primaryProviderType = null;
        string? verifierProviderType = null;
        bool primaryUsesLoopbackHttp = false;
        bool verifierUsesLoopbackHttp = false;

        if (string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            errors.Add($"AIMED__INFERENCE__BASEURL is required when Mode is '{options.Mode}'.");
        }
        else if (TryValidateEndpoint(options.BaseUrl, options.AllowLoopbackHttp, "BaseUrl", errors, out Uri? primaryUri, out primaryUsesLoopbackHttp))
        {
            ValidateAuthForEndpoint("Primary", options.Mode, options.Auth, options.ApiKey, options.AllowLoopbackHttp, primaryUri!, errors);
            primaryProviderType = ResolveProviderTypeWithPathCheck(options.Mode, primaryUri!, errors, "BaseUrl");
        }

        string? effectiveVerifierUrl = string.IsNullOrWhiteSpace(options.VerifierBaseUrl) ? options.BaseUrl : options.VerifierBaseUrl;
        InferenceAuthMode effectiveVerifierAuth = options.VerifierAuth ?? options.Auth;
        string? effectiveVerifierApiKey = string.IsNullOrWhiteSpace(options.VerifierApiKey) ? options.ApiKey : options.VerifierApiKey;

        if (!string.IsNullOrWhiteSpace(effectiveVerifierUrl)
            && TryValidateEndpoint(effectiveVerifierUrl, options.AllowLoopbackHttp, "VerifierBaseUrl", errors, out Uri? verifierUri, out verifierUsesLoopbackHttp))
        {
            ValidateAuthForEndpoint("Verifier", options.Mode, effectiveVerifierAuth, effectiveVerifierApiKey, options.AllowLoopbackHttp, verifierUri!, errors);
            verifierProviderType = string.IsNullOrWhiteSpace(options.VerifierProviderType)
                ? ResolveProviderTypeWithPathCheck(options.Mode, verifierUri!, errors, "VerifierBaseUrl")
                : options.VerifierProviderType.Trim();
        }

        return new InferenceValidationResult(
            IsValid: errors.Count == 0,
            Errors: errors,
            PrimaryProviderType: primaryProviderType,
            VerifierProviderType: verifierProviderType,
            PrimaryUsesLoopbackHttp: primaryUsesLoopbackHttp,
            VerifierUsesLoopbackHttp: verifierUsesLoopbackHttp);
    }

    private static string ResolveProviderTypeWithPathCheck(LlmInferenceMode mode, Uri endpointUri, List<string> errors, string propertyName)
    {
        if (mode == LlmInferenceMode.AzureFoundry)
        {
            string normalizedPath = endpointUri.AbsolutePath.TrimEnd('/');
            if (string.Equals(normalizedPath, "/api/projects", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{propertyName} targeting '/api/projects/' must include a non-empty project name segment.");
            }
        }

        return ResolveProviderType(mode, endpointUri);
    }

    private static string ResolveAzureFoundryProviderType(Uri endpointUri)
    {
        string normalizedPath = endpointUri.AbsolutePath.TrimEnd('/');
        bool isOpenAiV1OrModelsRoute =
            normalizedPath.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase)
            || normalizedPath.EndsWith("/models", StringComparison.OrdinalIgnoreCase);

        return isOpenAiV1OrModelsRoute ? OpenAiProviderType : AzureProviderType;
    }

    private static bool TryValidateEndpoint(
        string rawUrl,
        bool allowLoopbackHttp,
        string propertyName,
        List<string> errors,
        out Uri? parsedUri,
        out bool usesLoopbackHttp)
    {
        parsedUri = null;
        usesLoopbackHttp = false;

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? candidate) || string.IsNullOrWhiteSpace(candidate.Host))
        {
            errors.Add($"{propertyName} must be a valid absolute URI.");
            return false;
        }

        if (!string.IsNullOrEmpty(candidate.UserInfo))
        {
            errors.Add($"{propertyName} must not embed credentials in URI user-info.");
            return false;
        }

        if (string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            parsedUri = candidate;
            return true;
        }

        if (string.Equals(candidate.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            if (!allowLoopbackHttp)
            {
                errors.Add($"{propertyName} uses plaintext 'http://', which is rejected unless AllowLoopbackHttp is true on a verified loopback host.");
                return false;
            }

            if (!IsVerifiedLoopbackHost(candidate))
            {
                errors.Add($"{propertyName} uses plaintext 'http://' on non-loopback host '{candidate.DnsSafeHost}'. Remote endpoints require 'https://'.");
                return false;
            }

            parsedUri = candidate;
            usesLoopbackHttp = true;
            return true;
        }

        errors.Add($"{propertyName} uses unsupported URI scheme '{candidate.Scheme}'. Only 'https://' (or opt-in loopback 'http://') is allowed.");
        return false;
    }

    private static void ValidateAuthForEndpoint(
        string roleLabel,
        LlmInferenceMode mode,
        InferenceAuthMode authMode,
        string? apiKey,
        bool allowLoopbackHttp,
        Uri endpointUri,
        List<string> errors)
    {
        switch (authMode)
        {
            case InferenceAuthMode.ApiKey:
                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    errors.Add($"{roleLabel} endpoint configured with Auth = 'api_key' requires a non-empty API key.");
                }

                break;

            case InferenceAuthMode.EntraId:
                if (mode != LlmInferenceMode.AzureFoundry)
                {
                    errors.Add($"{roleLabel} endpoint configured with Auth = 'entra_id' is supported only when Mode is 'azure_foundry'.");
                }

                break;

            case InferenceAuthMode.None:
                if (!allowLoopbackHttp || !IsVerifiedLoopbackHost(endpointUri))
                {
                    errors.Add($"{roleLabel} endpoint cannot use Auth = 'none' unless AllowLoopbackHttp is true and the host is verified loopback ('127.0.0.1', '::1', or 'localhost').");
                }

                break;

            default:
                errors.Add($"{roleLabel} endpoint specifies an unsupported InferenceAuthMode '{authMode}'.");
                break;
        }
    }
}
