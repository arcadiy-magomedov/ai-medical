using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Observability;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiMedical.Harness.Inference;

#pragma warning disable MCPSDK001 // Scoped strictly to Microsoft.Copilot.SDK v2 transport adapter

/// <summary>
/// Live production <see cref="ICopilotAgentTransport"/> backed by <see cref="CopilotClient"/> in <see cref="CopilotClientMode.Empty"/>
/// and <see cref="SessionInferenceOptionsFactory"/>.
/// </summary>
public sealed partial class CopilotSdkAgentTransport : ICopilotAgentTransport
{
    private static readonly JsonSerializerOptions _wireSerializerOptions = StructuredResponseNormalizer.CreateTolerantWireOptions();
    private static readonly JsonSerializerOptions _schemaGeneratorOptions = StructuredResponseNormalizer.CreateSchemaGenerationOptions();

    private readonly CopilotHarnessOptions _options;
    private readonly SessionInferenceOptionsFactory _optionsFactory;
    private readonly ILogger<CopilotSdkAgentTransport> _logger;
    private readonly ConcurrentDictionary<string, byte> _unavailableCopilotModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _modelsRequiringRawJsonSchema = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _stateGate = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private CopilotClient? _client;
    private Task? _disposeTask;
    private int _lifecycleRefCount = 1;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="CopilotSdkAgentTransport"/> class.
    /// </summary>
    /// <param name="options">Hardened harness options including <see cref="CopilotHarnessOptions.EmptyJailDirectory"/> and <see cref="CopilotHarnessOptions.Inference"/>.</param>
    /// <param name="optionsFactory">Session inference options factory.</param>
    /// <param name="logger">Optional PHI-safe logger.</param>
    public CopilotSdkAgentTransport(
        CopilotHarnessOptions options,
        SessionInferenceOptionsFactory optionsFactory,
        ILogger<CopilotSdkAgentTransport>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(optionsFactory);

        _options = options;
        _optionsFactory = optionsFactory;
        _logger = logger ?? NullLogger<CopilotSdkAgentTransport>.Instance;
    }

    /// <inheritdoc />
    public async Task<TResponse> ExecuteStructuredTurnAsync<TResponse>(
        AgentTurnRequest request,
        CancellationToken ct)
        where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(request);
        if (AgentTurnTelemetryExecutor.Current is null)
        {
            return await AgentTurnTelemetryExecutor
                .ExecuteStageAsync<TResponse>(this, request, TimeProvider.System, _logger, ct)
                .ConfigureAwait(false);
        }

        ObjectDisposedException.ThrowIf(!TryAcquireLifecycleLease(), this);

        try
        {
            CopilotClient client = await EnsureClientStartedAsync(ct).ConfigureAwait(false);
            TimeSpan effectiveTimeout = request.Timeout ?? _options.SpecialistTimeout;
            LogTurnDispatch(_logger, request.Role, request.ModelSlot, request.AllowedTools.Count);

            return await ExecuteTurnWithModelFallbackAsync<TResponse>(client, request, effectiveTimeout, ct).ConfigureAwait(false);
        }
        finally
        {
            ReleaseLifecycleLease();
        }
    }

    /// <summary>
    /// Strips optional Markdown code fences (<c>```json ... ```</c>) and surrounding prose from raw JSON assistant content.
    /// </summary>
    /// <param name="rawContent">Raw assistant text returned by an untyped turn.</param>
    /// <returns>Cleaned JSON text ready for <see cref="JsonSerializer"/>.</returns>
    internal static string StripMarkdownJsonFences(string? rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return string.Empty;
        }

        ReadOnlySpan<char> span = rawContent.AsSpan().Trim();
        if (span.StartsWith("```", StringComparison.Ordinal))
        {
            int firstNewline = span.IndexOf('\n');
            if (firstNewline >= 0)
            {
                span = span[(firstNewline + 1)..];
            }
            else
            {
                span = span[3..];
            }

            span = span.TrimEnd();
            if (span.EndsWith("```", StringComparison.Ordinal))
            {
                span = span[..^3];
            }

            span = span.Trim();
        }

        return span.ToString();
    }

    private async Task<TResponse> ExecuteTurnWithModelFallbackAsync<TResponse>(
        CopilotClient client,
        AgentTurnRequest request,
        TimeSpan effectiveTimeout,
        CancellationToken ct)
        where TResponse : class
    {
        string? configuredModel = SessionInferenceOptionsFactory.ResolveActiveModelIdentifier(_options.Inference, request.ModelSlot);
        bool useDefaultCopilotModel = _options.Inference.Mode == LlmInferenceMode.Copilot
            && (string.IsNullOrWhiteSpace(configuredModel) || _unavailableCopilotModels.ContainsKey(configuredModel));

        try
        {
            return await ExecuteTurnWithSchemaFallbackAsync<TResponse>(
                client,
                request,
                forceNullModel: useDefaultCopilotModel,
                effectiveTimeout,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            !useDefaultCopilotModel
            && _options.Inference.Mode == LlmInferenceMode.Copilot
            && IsCopilotModelUnavailableException(ex, configuredModel))
        {
            _ = _unavailableCopilotModels.TryAdd(configuredModel!, 0);
            LogCopilotModelFallback(_logger, request.Role, configuredModel!);
            return await ExecuteTurnWithSchemaFallbackAsync<TResponse>(
                client,
                request with { SessionId = null },
                forceNullModel: true,
                effectiveTimeout,
                ct).ConfigureAwait(false);
        }
    }

    private async Task<TResponse> ExecuteTurnWithSchemaFallbackAsync<TResponse>(
        CopilotClient client,
        AgentTurnRequest request,
        bool forceNullModel,
        TimeSpan effectiveTimeout,
        CancellationToken ct)
        where TResponse : class
    {
        CreateSessionOptions sessionOptions = CreateAttemptSessionOptions(request, forceNullModel, ct);
        string schemaCacheKey = sessionOptions.Model ?? "__default__";
        if (_options.Inference.Mode == LlmInferenceMode.Copilot || _modelsRequiringRawJsonSchema.ContainsKey(schemaCacheKey))
        {
            return await ExecuteRawJsonFallbackSessionAsync<TResponse>(
                client,
                request with { SessionId = null },
                forceNullModel,
                effectiveTimeout,
                ct).ConfigureAwait(false);
        }

        try
        {
            CopilotSession session = await client.CreateSessionAsync(sessionOptions, ct).ConfigureAwait(false);
            await using (session.ConfigureAwait(false))
            {
                using IDisposable? progressSub = AttachToolProgressSubscription(session, request);
                MessageOptions messageOptions = BuildSessionMessageOptions(request.ScrubbedUserPrompt, request.ImageAttachments);
                TResponse? response = await session
                    .SendAndWaitAsync<TResponse>(
                        messageOptions,
                        _schemaGeneratorOptions,
                        effectiveTimeout,
                        ct)
                    .ConfigureAwait(false);

                if (response is null || IsEmptyUnpopulatedStructuredPayload(response))
                {
                    throw new InvalidOperationException(
                        $"CopilotSession returned an empty structured payload for role '{request.Role}' ({typeof(TResponse).Name}).");
                }

                return StructuredResponseNormalizer.Normalize(response);
            }
        }
        catch (Exception ex) when (ShouldFallbackToRawJsonPrompt(ex, sessionOptions.Model))
        {
            _ = _modelsRequiringRawJsonSchema.TryAdd(schemaCacheKey, 0);
            LogRawJsonSchemaFallback(_logger, request.Role, typeof(TResponse).Name);
            return await ExecuteRawJsonFallbackSessionAsync<TResponse>(
                client,
                request with { SessionId = null },
                forceNullModel,
                effectiveTimeout,
                ct).ConfigureAwait(false);
        }
    }

    private static bool IsEmptyUnpopulatedStructuredPayload<TResponse>(TResponse response)
        where TResponse : class =>
        response switch
        {
            AiMedical.Domain.Clinical.GroundedClinicalAdviceDto advice =>
                string.IsNullOrWhiteSpace(advice.DetectedLocale)
                && (advice.Claims is null || advice.Claims.Count == 0)
                && string.IsNullOrWhiteSpace(advice.DisclaimerText),
            AiMedical.Harness.Training.PersonalTrainerAgentDraftDto draft =>
                string.IsNullOrWhiteSpace(draft.CoachingMessageLocalized)
                && draft.ProposedRoutine is null
                && string.IsNullOrWhiteSpace(draft.DisclaimerText),
            AiMedical.Harness.Clinical.ClinicalTriagePlanDto triage =>
                !triage.RequiresClarificationBeforeAdvice
                && triage.SelectedSpecialists is null
                && triage.CanonicalEvidenceQueries is null
                && triage.SuggestedQuestionChoices is null,
            AiMedical.Domain.Clinical.EntailmentVerdictDto verdict =>
                !verdict.LocalePurityVerified
                && !verdict.EmergencyHandlingVerified
                && !verdict.PediatricSafetyVerified
                && !verdict.AntiSycophancyVerified
                && (verdict.ClaimVerdicts is null || verdict.ClaimVerdicts.Count == 0)
                && (verdict.RevisionDirectives is null || verdict.RevisionDirectives.Count == 0),
            AiMedical.Domain.Training.TrainerSafetyVerdictDto trainerVerdict =>
                !trainerVerdict.PrerequisiteToolsVerified
                && !trainerVerdict.DiaryMetricsConsistent
                && !trainerVerdict.OrthopedicSafetyVerified
                && !trainerVerdict.LocalePurityVerified
                && (trainerVerdict.Defects is null || trainerVerdict.Defects.Count == 0)
                && (trainerVerdict.RevisionDirectives is null || trainerVerdict.RevisionDirectives.Count == 0),
            AiMedical.Harness.Clinical.ClinicalVisionIntakeResultDto vision =>
                string.IsNullOrWhiteSpace(vision.VisualObservationSummary)
                && (vision.TableReadings is null || vision.TableReadings.Count == 0)
                && (vision.ProseFacts is null || vision.ProseFacts.Count == 0),
            _ => false,
        };

    private static MessageOptions BuildSessionMessageOptions(
        string prompt,
        IReadOnlyList<AgentImageAttachment>? imageAttachments)
    {
        if (imageAttachments is not { Count: > 0 })
        {
            return new MessageOptions { Prompt = prompt };
        }

        List<Attachment> attachments = new(imageAttachments.Count);
        foreach (AgentImageAttachment image in imageAttachments)
        {
            if (image.SanitizedBytes.IsEmpty)
            {
                continue;
            }

            attachments.Add(new AttachmentBlob
            {
                Data = Convert.ToBase64String(image.SanitizedBytes.Span),
                MimeType = image.MimeType,
                DisplayName = string.IsNullOrWhiteSpace(image.DisplayName) ? "clinical-image.jpg" : image.DisplayName,
            });
        }

        return new MessageOptions
        {
            Prompt = prompt,
            Attachments = attachments.Count > 0 ? attachments : null,
        };
    }

    private async Task<TResponse> ExecuteRawJsonFallbackSessionAsync<TResponse>(
        CopilotClient client,
        AgentTurnRequest request,
        bool forceNullModel,
        TimeSpan effectiveTimeout,
        CancellationToken ct)
        where TResponse : class
    {
        AgentTurnTelemetryExecutor.Current?.MarkSchemaFallbackUsed();
        CreateSessionOptions fallbackOptions = CreateAttemptSessionOptions(request, forceNullModel, ct);
        JsonElement schemaElement = AIJsonUtilities.CreateJsonSchema(typeof(TResponse), serializerOptions: _schemaGeneratorOptions);
        string fallbackPrompt = BuildRawJsonFallbackPrompt(request.ScrubbedUserPrompt, schemaElement);

        CopilotSession fallbackSession = await client.CreateSessionAsync(fallbackOptions, ct).ConfigureAwait(false);
        await using (fallbackSession.ConfigureAwait(false))
        {
            using IDisposable? progressSub = AttachToolProgressSubscription(fallbackSession, request);
            MessageOptions fallbackMessage = BuildSessionMessageOptions(fallbackPrompt, request.ImageAttachments);
            AssistantMessageEvent? assistantEvent = await fallbackSession
                .SendAndWaitAsync(fallbackMessage, effectiveTimeout, ct)
                .ConfigureAwait(false);

            string cleanedJson = StripMarkdownJsonFences(assistantEvent?.Data?.Content);
            if (string.IsNullOrWhiteSpace(cleanedJson))
            {
                throw new InvalidOperationException(
                    $"CopilotSession fallback returned empty content for role '{request.Role}' ({typeof(TResponse).Name}).");
            }

            TResponse? parsed = DeserializeWithBraceSliceFallback<TResponse>(cleanedJson);
            if (parsed is null)
            {
                throw new InvalidOperationException(
                    $"CopilotSession fallback deserialized null for role '{request.Role}' ({typeof(TResponse).Name}).");
            }

            return StructuredResponseNormalizer.Normalize(parsed);
        }
    }

    private static IDisposable? AttachToolProgressSubscription(CopilotSession session, AgentTurnRequest request)
    {
        ITurnProgressSink? sink = request.ProgressSink;
        if (sink is null)
        {
            return null;
        }

        return session.On<ToolExecutionStartEvent>(evt =>
        {
            string? toolName = evt.Data?.ToolName;
            if (string.IsNullOrWhiteSpace(toolName))
            {
                return;
            }

            string stageLabel = SpecialistPersonaPromptCatalog.FormatToolStageLabel(toolName, request.TargetLocale);
            _ = DispatchToolProgressSafelyAsync(sink, stageLabel);
        });
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Best-effort streaming draft progress must never fault an in-flight Copilot session.")]
    private static async Task DispatchToolProgressSafelyAsync(ITurnProgressSink sink, string stageLabel)
    {
        try
        {
            await sink.ReportStageAsync(stageLabel, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort draft notification only.
        }
    }

    private CreateSessionOptions CreateAttemptSessionOptions(
        AgentTurnRequest request,
        bool forceNullModel,
        CancellationToken ct)
    {
        CreateSessionOptions sessionOptions = _optionsFactory.CreateSessionOptions(_options, request, ct);
        if (forceNullModel)
        {
            sessionOptions.Model = null;
        }

        return sessionOptions;
    }

    private bool ShouldFallbackToRawJsonPrompt(Exception ex, string? activeModel)
    {
        if (ex is OperationCanceledException)
        {
            return false;
        }

        if (_options.Inference.Mode == LlmInferenceMode.Copilot && IsCopilotModelUnavailableException(ex, activeModel))
        {
            return false;
        }

        if (ex is JsonException or InvalidOperationException)
        {
            return true;
        }

        return ex is RemoteRpcException rpcEx && MentionsSchemaOrFormatRejection(rpcEx);
    }

    private static bool MentionsSchemaOrFormatRejection(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            string msg = current.Message ?? string.Empty;
            if (msg.Contains("response_format", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("json_schema", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("ResponseSchema", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("schema", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCopilotModelUnavailableException(Exception ex, string? configuredModel)
    {
        if (string.IsNullOrWhiteSpace(configuredModel) || ex is OperationCanceledException)
        {
            return false;
        }

        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            string msg = current.Message ?? string.Empty;
            bool mentionsModel = msg.Contains("model", StringComparison.OrdinalIgnoreCase)
                || msg.Contains(configuredModel, StringComparison.OrdinalIgnoreCase);
            if (!mentionsModel)
            {
                continue;
            }

            if (msg.Contains("not available", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("not supported", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("unsupported", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("not found", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("unknown", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("invalid", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("not enabled", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("no access", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("forbidden", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("plan", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildRawJsonFallbackPrompt(string scrubbedUserPrompt, JsonElement schemaElement) =>
        $"{scrubbedUserPrompt}\n\n" +
        "OUTPUT FORMAT REQUIREMENT: Return ONLY a single valid JSON object conforming strictly to the JSON Schema below. " +
        "Do NOT wrap the JSON in markdown code fences and do NOT emit any text before or after the JSON object.\n" +
        $"JSON_SCHEMA:\n{schemaElement.GetRawText()}";

    private static TResponse? DeserializeWithBraceSliceFallback<TResponse>(string cleanedJson)
        where TResponse : class
    {
        try
        {
            return JsonSerializer.Deserialize<TResponse>(cleanedJson, _wireSerializerOptions);
        }
        catch (JsonException)
        {
            int firstBrace = cleanedJson.IndexOf('{', StringComparison.Ordinal);
            int lastBrace = cleanedJson.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                string sliced = cleanedJson[firstBrace..(lastBrace + 1)];
                return JsonSerializer.Deserialize<TResponse>(sliced, _wireSerializerOptions);
            }

            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Task disposeTask;
        lock (_stateGate)
        {
            _disposed = true;
            _disposeTask ??= DisposeCoreAsync();
            disposeTask = _disposeTask;
        }

        return new ValueTask(disposeTask);
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                CopilotClient? client;
                lock (_stateGate)
                {
                    client = _client;
                    _client = null;
                }

                if (client is not null)
                {
                    await client.StopAsync().ConfigureAwait(false);
                    await client.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }
        finally
        {
            ReleaseLifecycleLease();
        }
    }

    private async Task<CopilotClient> EnsureClientStartedAsync(CancellationToken ct)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null)
            {
                return _client;
            }
        }

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_client is not null)
                {
                    return _client;
                }
            }

            EnsureJailDirectoryExists(_options.EmptyJailDirectory);
            CopilotClientOptions clientOptions = SessionInferenceOptionsFactory.CreateClientOptions(_options);
            CopilotClient? created = new(clientOptions);
            try
            {
                await created.StartAsync(ct).ConfigureAwait(false);
                bool disposedWhileStarting;
                lock (_stateGate)
                {
                    disposedWhileStarting = _disposed;
                    if (!disposedWhileStarting)
                    {
                        CopilotClient started = created;
                        _client = started;
                        created = null;
                        return started;
                    }
                }

                await created.StopAsync().ConfigureAwait(false);
                ObjectDisposedException.ThrowIf(disposedWhileStarting, this);
                return created;
            }
            finally
            {
                if (created is not null)
                {
                    await created.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private static void EnsureJailDirectoryExists(string emptyJailDirectory)
    {
        if (!Directory.Exists(emptyJailDirectory))
        {
            _ = Directory.CreateDirectory(emptyJailDirectory);
        }
    }

    private bool TryAcquireLifecycleLease()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return false;
            }

            _lifecycleRefCount++;
            return true;
        }
    }

    private void ReleaseLifecycleLease()
    {
        bool shouldDisposeSemaphore;
        lock (_stateGate)
        {
            shouldDisposeSemaphore = --_lifecycleRefCount == 0;
        }

        if (shouldDisposeSemaphore)
        {
            _lifecycleLock.Dispose();
        }
    }

    [LoggerMessage(
        EventId = 4101,
        Level = LogLevel.Debug,
        Message = "Dispatching CopilotSession structured turn for role {Role} on slot {Slot} with {AllowedToolCount} scoped tools.")]
    private static partial void LogTurnDispatch(
        ILogger logger,
        AgentRoleKind role,
        AgentModelSlot slot,
        int allowedToolCount);

    [LoggerMessage(
        EventId = 4102,
        Level = LogLevel.Warning,
        Message = "Configured Copilot model '{ConfiguredModel}' was rejected for role {Role}; retrying with account default model (Model = null).")]
    private static partial void LogCopilotModelFallback(
        ILogger logger,
        AgentRoleKind role,
        string configuredModel);

    [LoggerMessage(
        EventId = 4103,
        Level = LogLevel.Information,
        Message = "Structured ResponseSchema turn failed for role {Role} ({ResponseType}); retrying in fresh session with explicit JSON schema prompt.")]
    private static partial void LogRawJsonSchemaFallback(
        ILogger logger,
        AgentRoleKind role,
        string responseType);
}

#pragma warning restore MCPSDK001
