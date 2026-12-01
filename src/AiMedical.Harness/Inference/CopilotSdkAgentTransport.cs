using System.Text.Json;
using System.Text.Json.Serialization;
using AiMedical.Harness.Abstractions;
using Microsoft.Copilot;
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
    private static readonly JsonSerializerOptions _wireSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.Strict,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower),
        },
    };

    private readonly CopilotHarnessOptions _options;
    private readonly SessionInferenceOptionsFactory _optionsFactory;
    private readonly ILogger<CopilotSdkAgentTransport> _logger;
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
        ObjectDisposedException.ThrowIf(!TryAcquireLifecycleLease(), this);

        try
        {
            CopilotClient client = await EnsureClientStartedAsync(ct).ConfigureAwait(false);
            CreateSessionOptions sessionOptions = _optionsFactory.CreateSessionOptions(_options, request, ct);
            TimeSpan effectiveTimeout = request.Timeout ?? _options.SpecialistTimeout;

            LogTurnDispatch(_logger, request.Role, request.ModelSlot, request.AllowedTools.Count);

            CopilotSession session = await client.CreateSessionAsync(sessionOptions, ct).ConfigureAwait(false);
            await using (session.ConfigureAwait(false))
            {
                TResponse? response = await session
                    .SendAndWaitAsync<TResponse>(
                        request.ScrubbedUserPrompt,
                        _wireSerializerOptions,
                        effectiveTimeout,
                        ct)
                    .ConfigureAwait(false);

                if (response is null)
                {
                    throw new InvalidOperationException(
                        $"CopilotSession returned a null structured payload for role '{request.Role}' ({typeof(TResponse).Name}).");
                }

                return response;
            }
        }
        finally
        {
            ReleaseLifecycleLease();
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

            Directory.CreateDirectory(_options.EmptyJailDirectory);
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
}

#pragma warning restore MCPSDK001
