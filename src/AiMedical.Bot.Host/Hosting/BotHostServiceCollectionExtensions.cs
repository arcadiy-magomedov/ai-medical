using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Jobs;
using AiMedical.Bot.Host.MiniApp.Reducers;
using AiMedical.Bot.Host.MiniApp.Relay;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Ports;
using AiMedical.Grounding.Orchestration;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Inference;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Harness.Training;
using AiMedical.Storage.Catalog;
using AiMedical.Storage.Charts;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot;

namespace AiMedical.Bot.Host.Hosting;

/// <summary>
/// Registers the complete zero-inbound-port <c>AiMedical.Bot.Host</c> service graph into an <see cref="IServiceCollection"/>.
/// </summary>
internal static class BotHostServiceCollectionExtensions
{
    /// <summary>
    /// Registers SQLCipher vaults, domain ports, <c>AiMedical.Harness</c> orchestrators, redacted logging,
    /// outbound HTTPS Telegram transport, and <see cref="TelegramPollingBackgroundService"/>.
    /// </summary>
    /// <param name="services">Target service collection.</param>
    /// <param name="telegramOptions">Configured <see cref="TelegramOptions"/>.</param>
    /// <param name="hostOptions">Configured <see cref="AiMedHostOptions"/>.</param>
    /// <param name="inferenceOptions">Configured <see cref="LlmInferenceOptions"/>.</param>
    /// <param name="timeProvider">Optional deterministic <see cref="TimeProvider"/>.</param>
    /// <param name="miniAppOptions">Optional Two-Phase E2EE <see cref="MiniAppOptions"/>.</param>
    /// <returns>The configured <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddAiMedicalBotHost(
        this IServiceCollection services,
        TelegramOptions telegramOptions,
        AiMedHostOptions hostOptions,
        LlmInferenceOptions inferenceOptions,
        TimeProvider? timeProvider = null,
        MiniAppOptions? miniAppOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(telegramOptions);
        ArgumentNullException.ThrowIfNull(hostOptions);
        ArgumentNullException.ThrowIfNull(inferenceOptions);

        MiniAppOptions effectiveMiniApp = miniAppOptions ?? new MiniAppOptions();
        services.TryAddSingleton(timeProvider ?? TimeProvider.System);
        services.AddSingleton<IValidateOptions<TelegramOptions>, BotHostOptionsValidator>();
        services.AddSingleton<IValidateOptions<AiMedHostOptions>, BotHostOptionsValidator>();
        services.AddSingleton<IValidateOptions<LlmInferenceOptions>, BotHostOptionsValidator>();
        services.AddSingleton<IValidateOptions<MiniAppOptions>, BotHostOptionsValidator>();

        services.AddSingleton<IOptionsFactory<TelegramOptions>>(sp =>
            new PreboundValidatedOptionsFactory<TelegramOptions>(telegramOptions, sp.GetServices<IValidateOptions<TelegramOptions>>()));
        services.AddSingleton<IOptionsFactory<AiMedHostOptions>>(sp =>
            new PreboundValidatedOptionsFactory<AiMedHostOptions>(hostOptions, sp.GetServices<IValidateOptions<AiMedHostOptions>>()));
        services.AddSingleton<IOptionsFactory<LlmInferenceOptions>>(sp =>
            new PreboundValidatedOptionsFactory<LlmInferenceOptions>(inferenceOptions, sp.GetServices<IValidateOptions<LlmInferenceOptions>>()));
        services.AddSingleton<IOptionsFactory<MiniAppOptions>>(sp =>
            new PreboundValidatedOptionsFactory<MiniAppOptions>(effectiveMiniApp, sp.GetServices<IValidateOptions<MiniAppOptions>>()));

        services.AddOptionsWithValidateOnStart<TelegramOptions>();
        services.AddOptionsWithValidateOnStart<AiMedHostOptions>();
        services.AddOptionsWithValidateOnStart<LlmInferenceOptions>();
        services.AddOptionsWithValidateOnStart<MiniAppOptions>();

        services.AddLogging();
        BotSecretRedactor redactor = new(
            telegramOptions,
            inferenceOptions,
            [
                Environment.GetEnvironmentVariable("AIMED__MASTERKEYBASE64"),
                hostOptions.GitHubToken,
                Environment.GetEnvironmentVariable("COPILOT_GITHUB_TOKEN"),
                Environment.GetEnvironmentVariable("GH_TOKEN"),
                Environment.GetEnvironmentVariable("GITHUB_TOKEN"),
            ],
            effectiveMiniApp);
        services.TryAddSingleton(redactor);
        services.UseRedactingLoggerProviders();

        RegisterStorageServices(services, hostOptions);
        RegisterHarnessAndGroundingServices(services, hostOptions, inferenceOptions);
        RegisterTelegramTransportAndWorker(services);
        RegisterMiniAppRelayServices(services);

        return services;
    }

    /// <summary>
    /// Wraps every registered <see cref="ILoggerProvider"/> in <see cref="RedactingLoggerProvider"/> and configures
    /// <see cref="ILoggerFactory"/> so all host and test log sinks pass exclusively through <see cref="BotSecretRedactor"/>.
    /// </summary>
    /// <param name="services">Target service collection.</param>
    /// <returns>The configured <see cref="IServiceCollection"/>.</returns>
    internal static IServiceCollection UseRedactingLoggerProviders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        int providerCount = 0;
        for (int i = 0; i < services.Count; i++)
        {
            ServiceDescriptor descriptor = services[i];
            if (descriptor.ServiceType != typeof(ILoggerProvider))
            {
                continue;
            }

            providerCount++;
            if (descriptor.ImplementationType == typeof(RedactingLoggerProvider)
                || descriptor.ImplementationInstance is RedactingLoggerProvider)
            {
                continue;
            }

            services[i] = CreateRedactedLoggerProviderDescriptor(descriptor);
        }

        if (providerCount == 0)
        {
            services.AddSingleton<ILoggerProvider>(sp =>
                new RedactingLoggerProvider(
                    NullLoggerProvider.Instance,
                    sp.GetRequiredService<BotSecretRedactor>(),
                    disposeInner: false));
        }

        services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(sp =>
        {
            BotSecretRedactor secretRedactor = sp.GetRequiredService<BotSecretRedactor>();
            IEnumerable<ILoggerProvider> providers = sp.GetServices<ILoggerProvider>()
                .Select(p => p is RedactingLoggerProvider
                    ? p
                    : new RedactingLoggerProvider(p, secretRedactor, disposeInner: false));
            IOptionsMonitor<LoggerFilterOptions> filterOptions = sp.GetRequiredService<IOptionsMonitor<LoggerFilterOptions>>();
            IOptions<LoggerFactoryOptions>? factoryOptions = sp.GetService<IOptions<LoggerFactoryOptions>>();
            IExternalScopeProvider? scopeProvider = sp.GetService<IExternalScopeProvider>();
            return new LoggerFactory(providers, filterOptions, factoryOptions, scopeProvider);
        }));

        return services;
    }

    private static ServiceDescriptor CreateRedactedLoggerProviderDescriptor(ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is ILoggerProvider existingInstance)
        {
            return ServiceDescriptor.Singleton<ILoggerProvider>(sp =>
                new RedactingLoggerProvider(
                    existingInstance,
                    sp.GetRequiredService<BotSecretRedactor>(),
                    disposeInner: false));
        }

        if (descriptor.ImplementationFactory is Func<IServiceProvider, object> factory)
        {
            return ServiceDescriptor.Singleton<ILoggerProvider>(sp =>
            {
                var inner = (ILoggerProvider)factory(sp);
                return inner is RedactingLoggerProvider
                    ? inner
                    : new RedactingLoggerProvider(inner, sp.GetRequiredService<BotSecretRedactor>(), disposeInner: true);
            });
        }

        Type implementationType = descriptor.ImplementationType!;
        return ServiceDescriptor.Singleton<ILoggerProvider>(sp =>
        {
            var inner = (ILoggerProvider)ActivatorUtilities.CreateInstance(sp, implementationType);
            return inner is RedactingLoggerProvider
                ? inner
                : new RedactingLoggerProvider(inner, sp.GetRequiredService<BotSecretRedactor>(), disposeInner: true);
        });
    }

    private static void RegisterStorageServices(IServiceCollection services, AiMedHostOptions hostOptions)
    {
        services.TryAddSingleton(_ => new VaultKeyManager(hostOptions.DataRoot));
        services.TryAddSingleton<SqlCipherConnectionFactory>();
        services.TryAddSingleton<IControlPlaneRepository, SqliteControlPlaneRepository>();
        services.TryAddSingleton<SqliteMedicalVaultRepository>();
        services.TryAddSingleton<IBackgroundJobRepository>(sp =>
            new SqliteBackgroundJobRepository(
                sp.GetRequiredService<SqlCipherConnectionFactory>(),
                sp.GetRequiredService<IControlPlaneRepository>(),
                sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<SqliteUiSessionRepository>(sp =>
            new SqliteUiSessionRepository(
                sp.GetRequiredService<SqlCipherConnectionFactory>(),
                sp.GetRequiredService<IControlPlaneRepository>(),
                sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IEncryptedBlobStore, AesGcmEncryptedBlobStore>();
        services.TryAddSingleton<ILoincRxNormCatalog, EmbeddedLoincRxNormCatalog>();
        services.TryAddSingleton<IClinicalChartRenderer, InMemoryClinicalChartRenderer>();
        services.TryAddSingleton<ITrainingProgressionChartRenderer, InMemoryTrainingProgressionChartRenderer>();
        services.TryAddSingleton<IGroundingCacheRepository>(sp =>
            new SqliteGroundingCacheRepository(
                sp.GetRequiredService<SqlCipherConnectionFactory>(),
                sp.GetRequiredService<TimeProvider>()));
    }

    private static void RegisterHarnessAndGroundingServices(
        IServiceCollection services,
        AiMedHostOptions hostOptions,
        LlmInferenceOptions inferenceOptions)
    {
        services.TryAddSingleton<IOutboundPhiQueryFirewall, OutboundPhiQueryFirewall>();
        services.TryAddSingleton<LlmPromptPiiScrubber>();
        services.TryAddSingleton(_ => new LanguageMirroringService());
        services.TryAddSingleton(_ => new SessionInferenceOptionsFactory());
        services.TryAddSingleton(_ => new CopilotHarnessOptions
        {
            EmptyJailDirectory = hostOptions.EmptyJailDirectory,
            RuntimeStateDirectory = hostOptions.CopilotStateDirectory,
            GitHubToken = hostOptions.GitHubToken
                ?? Environment.GetEnvironmentVariable("COPILOT_GITHUB_TOKEN")
                ?? Environment.GetEnvironmentVariable("GH_TOKEN")
                ?? Environment.GetEnvironmentVariable("GITHUB_TOKEN"),
            Inference = inferenceOptions,
        });

        services.TryAddSingleton<GroundingHttpClientHolder>(_ => new GroundingHttpClientHolder(CreateHardenedOutboundHttpClient(TimeSpan.FromSeconds(20))));
        services.TryAddSingleton<IBiomedicalEvidenceProvider>(sp =>
            CompositeBiomedicalEvidenceProvider.CreateDefault(
                sp.GetRequiredService<GroundingHttpClientHolder>().Client,
                sp.GetRequiredService<IGroundingCacheRepository>(),
                sp.GetRequiredService<TimeProvider>(),
                firewall: sp.GetRequiredService<IOutboundPhiQueryFirewall>()));

        services.TryAddSingleton<ICopilotAgentTransport>(sp =>
            new CopilotSdkAgentTransport(
                sp.GetRequiredService<CopilotHarnessOptions>(),
                sp.GetRequiredService<SessionInferenceOptionsFactory>(),
                sp.GetService<ILogger<CopilotSdkAgentTransport>>()));

        services.TryAddSingleton<IClinicalHarnessOrchestrator>(sp =>
            new ClinicalHarnessOrchestrator(
                sp.GetRequiredService<ICopilotAgentTransport>(),
                sp.GetRequiredService<IBiomedicalEvidenceProvider>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IOutboundPhiQueryFirewall>(),
                sp.GetRequiredService<LlmPromptPiiScrubber>(),
                sp.GetRequiredService<LanguageMirroringService>(),
                sp.GetRequiredService<ILoincRxNormCatalog>(),
                sp.GetService<ILogger<ClinicalHarnessOrchestrator>>())
            {
                ControlPlane = sp.GetRequiredService<IControlPlaneRepository>(),
            });

        services.TryAddSingleton<IPersonalTrainerHarnessOrchestrator>(sp =>
            new PersonalTrainerHarnessOrchestrator(
                sp.GetRequiredService<ICopilotAgentTransport>(),
                sp.GetRequiredService<IBiomedicalEvidenceProvider>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IOutboundPhiQueryFirewall>(),
                sp.GetRequiredService<LlmPromptPiiScrubber>(),
                sp.GetRequiredService<LanguageMirroringService>(),
                sp.GetService<ILogger<PersonalTrainerHarnessOrchestrator>>())
            {
                PrehydratePrerequisites = true,
                ControlPlane = sp.GetRequiredService<IControlPlaneRepository>(),
            });
    }

    private static void RegisterTelegramTransportAndWorker(IServiceCollection services)
    {
        services.TryAddSingleton<TelegramHttpClientHolder>(_ => new TelegramHttpClientHolder(CreateHardenedOutboundHttpClient(TimeSpan.FromSeconds(45))));
        services.TryAddSingleton<ITelegramBotClient>(sp =>
        {
            TelegramOptions tg = sp.GetRequiredService<IOptions<TelegramOptions>>().Value;
            HttpClient httpClient = sp.GetRequiredService<TelegramHttpClientHolder>().Client;
            return new TelegramBotClient(tg.BotToken, httpClient);
        });

        services.TryAddSingleton<ITelegramBotTransport>(sp =>
            new TelegramBotClientAdapter(
                sp.GetRequiredService<ITelegramBotClient>(),
                sp.GetRequiredService<BotSecretRedactor>()));

        services.TryAddSingleton<IManagedBotTransportFactory>(sp =>
            new TelegramManagedBotTransportFactory(
                sp.GetRequiredService<TelegramHttpClientHolder>().Client,
                sp.GetRequiredService<BotSecretRedactor>()));

        services.TryAddSingleton<IBotUpdateDispatcher, BotUpdateDispatcher>();
        services.TryAddSingleton<IManagedBotHostManager, ManagedBotHostManager>();
        services.TryAddSingleton<BotHostStartupInitializer>();
        services.AddHostedService<TelegramPollingBackgroundService>();
        services.AddHostedService<DurableJobRecoveryService>();
    }

    private static void RegisterMiniAppRelayServices(IServiceCollection services)
    {
        services.TryAddSingleton<RelayHttpClientHolder>(_ =>
            new RelayHttpClientHolder(CreateHardenedOutboundHttpClient(TimeSpan.FromSeconds(60))));
        services.TryAddSingleton<IMiniAppRelayClient>(sp =>
            new HttpMiniAppRelayClient(
                sp.GetRequiredService<RelayHttpClientHolder>().Client,
                sp.GetRequiredService<IOptions<MiniAppOptions>>(),
                sp.GetRequiredService<BotSecretRedactor>()));
        services.TryAddSingleton<MiniAppSessionReducer>();
        services.TryAddSingleton<RelayLongPollingBackgroundService>();
        services.AddHostedService(sp => sp.GetRequiredService<RelayLongPollingBackgroundService>());
    }

    internal static HttpClient CreateHardenedOutboundHttpClient(TimeSpan timeout)
    {
        SocketsHttpHandler? handler = new();
        try
        {
            handler.AllowAutoRedirect = false;
            handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5);
            handler.ConnectTimeout = TimeSpan.FromSeconds(10);

            HttpClient client = new(handler, disposeHandler: true);
            handler = null;
            try
            {
                client.Timeout = timeout;
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        finally
        {
            handler?.Dispose();
        }
    }

    private sealed class TelegramHttpClientHolder(HttpClient client) : IDisposable
    {
        public HttpClient Client { get; } = client;

        public void Dispose() => Client.Dispose();
    }

    private sealed class GroundingHttpClientHolder(HttpClient client) : IDisposable
    {
        public HttpClient Client { get; } = client;

        public void Dispose() => Client.Dispose();
    }

    private sealed class RelayHttpClientHolder(HttpClient client) : IDisposable
    {
        public HttpClient Client { get; } = client;

        public void Dispose() => Client.Dispose();
    }

    private sealed class PreboundValidatedOptionsFactory<TOptions>(
        TOptions instance,
        IEnumerable<IValidateOptions<TOptions>> validators) : IOptionsFactory<TOptions>
        where TOptions : class
    {
        public TOptions Create(string name)
        {
            List<string>? failures = null;
            foreach (IValidateOptions<TOptions> validator in validators)
            {
                ValidateOptionsResult result = validator.Validate(name, instance);
                if (result.Failed)
                {
                    failures ??= [];
                    if (result.Failures is not null)
                    {
                        failures.AddRange(result.Failures);
                    }
                    else if (!string.IsNullOrWhiteSpace(result.FailureMessage))
                    {
                        failures.Add(result.FailureMessage);
                    }
                }
            }

            if (failures is { Count: > 0 })
            {
                throw new OptionsValidationException(name, typeof(TOptions), failures);
            }

            return instance;
        }
    }
}
