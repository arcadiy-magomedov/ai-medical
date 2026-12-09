using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Grounding.Orchestration;
using AiMedical.Grounding.Provenance;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Training;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Azure.Core;
using Azure.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace AiMedical.UnitTests;

internal static class TestDoubles
{
    internal static class TestConstants
    {
        public const string RedactedApiKeyPlaceholder = "TEST_REDACTED_API_KEY_PLACEHOLDER";
        public const string RedactedVerifierKeyPlaceholder = "TEST_REDACTED_VERIFIER_API_KEY_PLACEHOLDER";
        public const string GuardSafeTelegramBotToken = "000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        public const string DefaultBotUsername = "aimed_clinical_bot";
    }

    internal sealed class DisposableHostGraph : IDisposable
    {
        [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Test host graph composition helper.")]
        public DisposableHostGraph(
            VaultKeyManager keyManager,
            SqlCipherConnectionFactory connectionFactory,
            TimeProvider timeProvider,
            FakeTelegramBotTransport? transport = null,
            StaticBiomedicalEvidenceProvider? evidenceProvider = null,
            ScriptedCopilotAgentTransport? agentTransport = null,
            BotSecretRedactor? secretRedactor = null,
            ILogger<BotUpdateDispatcher>? logger = null,
            ILoggerFactory? loggerFactory = null,
            MiniAppOptions? miniAppOptions = null)
        {
            Transport = transport ?? new FakeTelegramBotTransport();
            ControlRepo = new SqliteControlPlaneRepository(connectionFactory);
            VaultRepo = new SqliteMedicalVaultRepository(connectionFactory);
            BlobStore = new AesGcmEncryptedBlobStore(keyManager);
            EvidenceProvider = evidenceProvider ?? new StaticBiomedicalEvidenceProvider(timeProvider);
            AgentTransport = agentTransport ?? ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(EvidenceProvider, timeProvider);

            var clinicalOrchestrator = new ClinicalHarnessOrchestrator(
                AgentTransport,
                EvidenceProvider,
                timeProvider,
                logger: loggerFactory?.CreateLogger<ClinicalHarnessOrchestrator>())
            {
                ControlPlane = ControlRepo,
            };
            var trainerOrchestrator = new PersonalTrainerHarnessOrchestrator(
                AgentTransport,
                EvidenceProvider,
                timeProvider,
                logger: loggerFactory?.CreateLogger<PersonalTrainerHarnessOrchestrator>())
            {
                PrehydratePrerequisites = true,
                ControlPlane = ControlRepo,
            };

            Dispatcher = new BotUpdateDispatcher(
                Transport,
                ControlRepo,
                VaultRepo,
                connectionFactory,
                BlobStore,
                clinicalOrchestrator,
                trainerOrchestrator,
                timeProvider,
                secretRedactor: secretRedactor,
                logger: logger ?? loggerFactory?.CreateLogger<BotUpdateDispatcher>(),
                miniAppOptions: miniAppOptions is not null ? Options.Create(miniAppOptions) : null);
        }

        public FakeTelegramBotTransport Transport { get; }

        public SqliteControlPlaneRepository ControlRepo { get; }

        public SqliteMedicalVaultRepository VaultRepo { get; }

        public AesGcmEncryptedBlobStore BlobStore { get; }

        public StaticBiomedicalEvidenceProvider EvidenceProvider { get; }

        public ScriptedCopilotAgentTransport AgentTransport { get; }

        public BotUpdateDispatcher Dispatcher { get; }

        public void Dispose()
        {
            Dispatcher.Dispose();
            AgentTransport.Dispose();
        }
    }

    internal sealed class TempVaultWorkspace : IDisposable
    {
        private bool _disposed;

        public TempVaultWorkspace(DateTimeOffset? initialUtc = null)
        {
            Clock = new FakeTimeProvider(initialUtc ?? new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
            string baseVaultsDir = Path.Combine(AppContext.BaseDirectory, "test-vaults");
            Directory.CreateDirectory(baseVaultsDir);
            DataRoot = Path.Combine(baseVaultsDir, UuidV7.FormatCanonical(Guid.CreateVersion7()));
            Directory.CreateDirectory(DataRoot);
        }

        public FakeTimeProvider Clock { get; }

        public string DataRoot { get; }

        public Dictionary<string, string?> CreateCliEnvironment(
            bool includeDataRoot = true,
            bool includeBotToken = false)
        {
            var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["COPILOT_TELEMETRY_DISABLED"] = "true",
                ["TELEGRAM__BOTUSERNAME"] = TestConstants.DefaultBotUsername,
            };

            if (includeDataRoot)
            {
                env["AIMED__DATAROOT"] = DataRoot;
            }

            if (includeBotToken)
            {
                env["TELEGRAM__BOTTOKEN"] = TestConstants.GuardSafeTelegramBotToken;
            }

            return env;
        }

        public string CreateChildDirectory(string relativeName)
        {
            string path = Path.Combine(DataRoot, relativeName);
            Directory.CreateDirectory(path);
            return path;
        }

        public static string FindRepoRoot()
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current is not null && !File.Exists(Path.Combine(current.FullName, "AiMedical.slnx")))
            {
                current = current.Parent;
            }

            return current?.FullName ?? throw new InvalidOperationException("Could not locate repository root containing AiMedical.slnx.");
        }

        public static void AssertValidInMemoryPng(
            ReadOnlyMemory<byte> pngBytes,
            int expectedWidth = 1200,
            int expectedHeight = 720)
        {
            ReadOnlySpan<byte> bytes = pngBytes.Span;
            ReadOnlySpan<byte> expectedSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            Assert.True(bytes.Length > 64, "PNG buffer is unexpectedly truncated.");
            Assert.True(bytes[..8].SequenceEqual(expectedSignature), "PNG 8-byte magic header mismatch.");

            uint ihdrLength = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8, 4));
            Assert.Equal(13u, ihdrLength);
            Assert.True(bytes.Slice(12, 4).SequenceEqual("IHDR"u8), "First PNG chunk must be IHDR.");

            int actualWidth = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16, 4));
            int actualHeight = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20, 4));
            Assert.Equal(expectedWidth, actualWidth);
            Assert.Equal(expectedHeight, actualHeight);

            bool sawIdat = false;
            bool sawIend = false;
            int offset = 8;
            while (offset + 12 <= bytes.Length)
            {
                int chunkLength = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(offset, 4));
                Assert.True(chunkLength >= 0 && offset + 12 + chunkLength <= bytes.Length, "Malformed PNG chunk bounds.");
                ReadOnlySpan<byte> chunkType = bytes.Slice(offset + 4, 4);
                if (chunkType.SequenceEqual("IDAT"u8))
                {
                    sawIdat = true;
                }
                else if (chunkType.SequenceEqual("IEND"u8))
                {
                    sawIend = true;
                    Assert.Equal(0, chunkLength);
                    Assert.Equal(bytes.Length, offset + 12);
                    break;
                }

                offset += 12 + chunkLength;
            }

            Assert.True(sawIdat, "PNG stream must contain at least one IDAT compressed image data chunk.");
            Assert.True(sawIend, "PNG stream must end with an IEND trailer chunk.");
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            SqliteConnection.ClearAllPools();
            if (!Directory.Exists(DataRoot))
            {
                return;
            }

            try
            {
                Directory.Delete(DataRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup if OS handle release lags briefly.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup for restrictive test ACL directories.
            }
        }
    }

    internal sealed class FakeEntraTokenCredential : TokenCredential
    {
        private readonly Func<TokenRequestContext, int, AccessToken> _tokenFactory;
        private readonly ConcurrentQueue<TokenRequestContext> _contexts = new();
        private int _callCount;

        public FakeEntraTokenCredential(Func<TokenRequestContext, int, AccessToken> tokenFactory)
        {
            _tokenFactory = tokenFactory ?? throw new ArgumentNullException(nameof(tokenFactory));
        }

        public int CallCount => Volatile.Read(ref _callCount);

        public IReadOnlyCollection<TokenRequestContext> RequestedContexts => _contexts.ToArray();

        public static FakeEntraTokenCredential FromStaticToken(string tokenValue, DateTimeOffset expiresOn) =>
            new((_, _) => new AccessToken(tokenValue, expiresOn));

        public static FakeEntraTokenCredential Failing(string failureMessage) =>
            new((_, _) => throw new AuthenticationFailedException(failureMessage));

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int attempt = Interlocked.Increment(ref _callCount);
            _contexts.Enqueue(requestContext);
            return _tokenFactory(requestContext, attempt);
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }

    internal sealed record CapturedHttpRequest(
        HttpMethod Method,
        Uri RequestUri,
        string? AuthorizationScheme,
        string? AuthorizationParameter,
        string? ApiKeyHeader);

    internal sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        private readonly ConcurrentQueue<CapturedHttpRequest> _requests = new();

        public RecordingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> syncResponder)
        {
            ArgumentNullException.ThrowIfNull(syncResponder);
            _responder = (req, _) => Task.FromResult(syncResponder(req));
        }

        public IReadOnlyList<CapturedHttpRequest> CapturedRequests => _requests.ToArray();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();

            string? apiKey = request.Headers.TryGetValues("api-key", out IEnumerable<string>? values)
                ? values.FirstOrDefault()
                : null;

            _requests.Enqueue(new CapturedHttpRequest(
                request.Method,
                request.RequestUri ?? new Uri("about:blank"),
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter,
                apiKey));

            return _responder(request, cancellationToken);
        }

        public static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string jsonBody) =>
            new(statusCode)
            {
                Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json"),
            };

        public static HttpResponseMessage XmlResponse(HttpStatusCode statusCode, string xmlBody) =>
            new(statusCode)
            {
                Content = new StringContent(xmlBody, System.Text.Encoding.UTF8, "application/xml"),
            };
    }

    internal sealed record SentBotTextRecord(
        int MessageId,
        long ChatId,
        int MessageThreadId,
        string Text,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? InlineKeyboard,
        bool ProtectContent,
        BotWebAppKeyboardButton? WebAppReplyButton = null,
        bool RemovedReplyKeyboard = false);

    internal sealed record SentBotPhotoRecord(
        int MessageId,
        long ChatId,
        int MessageThreadId,
        string FileName,
        string? Caption,
        byte[] PngBytes,
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? InlineKeyboard);

    internal sealed record SentBotDraftRecord(
        long ChatId,
        long DraftId,
        int MessageThreadId,
        string Text,
        bool IsRich,
        bool CanStop);

    internal sealed class FakeTelegramBotTransport : ITelegramBotTransport
    {
        private readonly ConcurrentDictionary<string, byte[]> _filesById = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<long, string> _managedBotTokens = new();
        private readonly ConcurrentQueue<SentBotTextRecord> _sentTexts = new();
        private readonly ConcurrentQueue<SentBotTextRecord> _sentRichMessages = new();
        private readonly ConcurrentQueue<SentBotDraftRecord> _sentDrafts = new();
        private readonly ConcurrentQueue<SentBotTextRecord> _editedTexts = new();
        private readonly ConcurrentQueue<(long ChatId, int ThreadId, string Title)> _createdTopics = new();
        private readonly ConcurrentQueue<(int ThreadId, int? IconColor)> _createdTopicColors = new();
        private readonly ConcurrentQueue<SentBotPhotoRecord> _sentPhotos = new();
        private readonly ConcurrentQueue<string> _downloadedFileIds = new();
        private readonly ConcurrentQueue<string> _answeredCallbackIds = new();
        private readonly ConcurrentQueue<(long ChatId, int MessageId)> _deletedMessages = new();
        private readonly ConcurrentQueue<(long ChatId, int MessageId)> _pinnedMessages = new();
        private readonly ConcurrentQueue<(long ChatId, int MessageThreadId)> _sentChatActions = new();
        private readonly ConcurrentQueue<(string? LanguageCode, IReadOnlyList<BotMenuCommand> Commands)> _registeredCommands = new();
        private readonly ConcurrentQueue<string?> _deletedCommandMenus = new();
        private readonly ConcurrentQueue<(long ManagedBotUserId, bool IsAccessRestricted)> _accessUpdates = new();
        private int _nextMessageId = 1000;
        private int _nextForumThreadId = 100;

        public bool HasTopicsEnabled { get; set; } = true;

        public bool CanManageBots { get; set; }

        public string BotUsername { get; set; } = TestConstants.DefaultBotUsername;

        public Func<int?, CancellationToken, Task<IReadOnlyList<BotInboundUpdate>>>? CustomGetUpdatesAsync { get; set; }

        public Action<SentBotTextRecord>? OnTextSent { get; set; }

        public Action<SentBotDraftRecord>? OnDraftSent { get; set; }

        public IReadOnlyList<SentBotTextRecord> SentTexts => _sentTexts.ToArray();

        public IReadOnlyList<SentBotTextRecord> SentRichMessages => _sentRichMessages.ToArray();

        public IReadOnlyList<SentBotDraftRecord> SentDrafts => _sentDrafts.ToArray();

        public IReadOnlyList<SentBotTextRecord> EditedTexts => _editedTexts.ToArray();

        public IReadOnlyList<(long ChatId, int ThreadId, string Title)> CreatedForumTopics => _createdTopics.ToArray();

        public IReadOnlyList<(int ThreadId, int? IconColor)> CreatedForumTopicColors => _createdTopicColors.ToArray();

        public IReadOnlyList<SentBotPhotoRecord> SentPhotos => _sentPhotos.ToArray();

        public IReadOnlyList<string> DownloadedFileIds => _downloadedFileIds.ToArray();

        public IReadOnlyList<string> AnsweredCallbackIds => _answeredCallbackIds.ToArray();

        public IReadOnlyList<(long ChatId, int MessageId)> DeletedMessages => _deletedMessages.ToArray();

        public IReadOnlyList<(long ChatId, int MessageId)> PinnedMessages => _pinnedMessages.ToArray();

        public IReadOnlyList<(long ChatId, int MessageThreadId)> SentChatActions => _sentChatActions.ToArray();

        public IReadOnlyList<(string? LanguageCode, IReadOnlyList<BotMenuCommand> Commands)> RegisteredCommands => _registeredCommands.ToArray();

        public IReadOnlyList<string?> DeletedCommandMenus => _deletedCommandMenus.ToArray();

        public IReadOnlyList<(long ManagedBotUserId, bool IsAccessRestricted)> ManagedBotAccessUpdates => _accessUpdates.ToArray();

        public int TotalOutboundInteractions =>
            _sentTexts.Count + _editedTexts.Count + _createdTopics.Count + _sentPhotos.Count + _answeredCallbackIds.Count + _sentChatActions.Count + _sentDrafts.Count;

        public void RegisterDownloadableFile(string fileId, ReadOnlyMemory<byte> content) =>
            _filesById[fileId] = content.ToArray();

        public void RegisterManagedBotToken(long managedBotUserId, string token) =>
            _managedBotTokens[managedBotUserId] = token;

        public Task<BotIdentityDto> GetMeAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new BotIdentityDto(999001L, BotUsername, HasTopicsEnabled, CanManageBots));
        }

        public Task<BotWebhookStatusDto> GetWebhookStatusAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new BotWebhookStatusDto(string.Empty, 0));
        }

        public Task DeleteWebhookAsync(bool dropPendingUpdates, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<BotInboundUpdate>> GetUpdatesAsync(
            int? offset,
            int limit,
            int timeoutSeconds,
            CancellationToken ct = default) =>
            CustomGetUpdatesAsync is not null
                ? CustomGetUpdatesAsync(offset, ct)
                : WaitUntilCancelledAsync(ct);

        private static async Task<IReadOnlyList<BotInboundUpdate>> WaitUntilCancelledAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return [];
        }

        public Task<int> SendTextMessageAsync(
            long chatId,
            int messageThreadId,
            string text,
            IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
            bool forceReply = false,
            bool protectContent = true,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            int msgId = Interlocked.Increment(ref _nextMessageId);
            var record = new SentBotTextRecord(msgId, chatId, messageThreadId, text, inlineKeyboard, protectContent);
            _sentTexts.Enqueue(record);
            OnTextSent?.Invoke(record);
            return Task.FromResult(msgId);
        }

        public Task<int> SendTextMessageAsync(
            long chatId,
            int messageThreadId,
            string text,
            BotWebAppKeyboardButton? webAppReplyButton,
            bool removeReplyKeyboard = false,
            bool protectContent = true,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            int msgId = Interlocked.Increment(ref _nextMessageId);
            var record = new SentBotTextRecord(
                msgId,
                chatId,
                messageThreadId,
                text,
                InlineKeyboard: null,
                protectContent,
                webAppReplyButton,
                removeReplyKeyboard);
            _sentTexts.Enqueue(record);
            OnTextSent?.Invoke(record);
            return Task.FromResult(msgId);
        }

        public Task EditMessageTextAsync(
            long chatId,
            int messageId,
            string text,
            IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _editedTexts.Enqueue(new SentBotTextRecord(messageId, chatId, 0, text, inlineKeyboard, ProtectContent: true));
            return Task.CompletedTask;
        }

        public Task AnswerCallbackQueryAsync(
            string callbackQueryId,
            string? text = null,
            bool showAlert = false,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _answeredCallbackIds.Enqueue(callbackQueryId);
            return Task.CompletedTask;
        }

        public Task<int> CreateForumTopicAsync(long chatId, string topicTitle, CancellationToken ct = default) =>
            CreateForumTopicAsync(chatId, topicTitle, iconColor: null, ct);

        public Task<int> CreateForumTopicAsync(long chatId, string topicTitle, int? iconColor, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            int threadId = Interlocked.Increment(ref _nextForumThreadId);
            _createdTopics.Enqueue((chatId, threadId, topicTitle));
            _createdTopicColors.Enqueue((threadId, iconColor));
            return Task.FromResult(threadId);
        }

        public Task<int> SendRichMessageAsync(
            long chatId,
            int messageThreadId,
            string richMarkdown,
            IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
            bool protectContent = true,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            int msgId = Interlocked.Increment(ref _nextMessageId);
            var record = new SentBotTextRecord(msgId, chatId, messageThreadId, richMarkdown, inlineKeyboard, protectContent);
            _sentRichMessages.Enqueue(record);
            _sentTexts.Enqueue(record);
            OnTextSent?.Invoke(record);
            return Task.FromResult(msgId);
        }

        public Task<int> SendRichMessageAsync(
            long chatId,
            int messageThreadId,
            string richMarkdown,
            BotWebAppKeyboardButton? webAppReplyButton,
            bool removeReplyKeyboard = false,
            bool protectContent = true,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            int msgId = Interlocked.Increment(ref _nextMessageId);
            var record = new SentBotTextRecord(
                msgId,
                chatId,
                messageThreadId,
                richMarkdown,
                InlineKeyboard: null,
                protectContent,
                webAppReplyButton,
                removeReplyKeyboard);
            _sentRichMessages.Enqueue(record);
            _sentTexts.Enqueue(record);
            OnTextSent?.Invoke(record);
            return Task.FromResult(msgId);
        }

        public Task SendMessageDraftAsync(
            long chatId,
            long draftId,
            int messageThreadId,
            string text,
            bool canStop = true,
            bool keepOnStop = false,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var draft = new SentBotDraftRecord(chatId, draftId, messageThreadId, text, IsRich: false, canStop);
            _sentDrafts.Enqueue(draft);
            OnDraftSent?.Invoke(draft);
            return Task.CompletedTask;
        }

        public Task SendRichMessageDraftAsync(
            long chatId,
            long draftId,
            int messageThreadId,
            string richMarkdown,
            bool canStop = true,
            bool keepOnStop = false,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var draft = new SentBotDraftRecord(chatId, draftId, messageThreadId, richMarkdown, IsRich: true, canStop);
            _sentDrafts.Enqueue(draft);
            OnDraftSent?.Invoke(draft);
            return Task.CompletedTask;
        }

        public Task SetMyCommandsAsync(
            IReadOnlyList<BotMenuCommand> commands,
            string? languageCode = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _registeredCommands.Enqueue((languageCode, commands));
            return Task.CompletedTask;
        }

        public Task DeleteMyCommandsAsync(string? languageCode = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _deletedCommandMenus.Enqueue(languageCode);
            return Task.CompletedTask;
        }

        public Task<string> GetManagedBotTokenAsync(long managedBotUserId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return _managedBotTokens.TryGetValue(managedBotUserId, out string? token)
                ? Task.FromResult(token)
                : Task.FromResult($"TEST_SYNTHETIC_MANAGED_BOT_TOKEN_{managedBotUserId}");
        }

        public Task SetManagedBotAccessSettingsAsync(
            long managedBotUserId,
            bool isAccessRestricted,
            IReadOnlyList<long>? addedUserIds = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _accessUpdates.Enqueue((managedBotUserId, isAccessRestricted));
            return Task.CompletedTask;
        }

        public Task<int> SendPhotoPngAsync(
            ReadOnlyMemory<byte> pngBytes,
            long chatId,
            int messageThreadId,
            string fileName = "chart.png",
            string? caption = null,
            IReadOnlyList<IReadOnlyList<BotInlineButton>>? inlineKeyboard = null,
            bool protectContent = true,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            int msgId = Interlocked.Increment(ref _nextMessageId);
            _sentPhotos.Enqueue(new SentBotPhotoRecord(msgId, chatId, messageThreadId, fileName, caption, pngBytes.ToArray(), inlineKeyboard));
            return Task.FromResult(msgId);
        }

        public Task<byte[]> DownloadFileToMemoryAsync(string fileId, int maxBytes, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _downloadedFileIds.Enqueue(fileId);
            if (!_filesById.TryGetValue(fileId, out byte[]? payload))
            {
                throw new FileNotFoundException($"No synthetic test payload registered for file_id '{fileId}'.");
            }

            if (payload.Length > maxBytes)
            {
                throw new InvalidOperationException("Synthetic payload exceeds maxBytes.");
            }

            return Task.FromResult(payload.ToArray());
        }

        public Task DeleteMessageIfPossibleAsync(long chatId, int messageId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _deletedMessages.Enqueue((chatId, messageId));
            return Task.CompletedTask;
        }

        public Task PinChatMessageIfPossibleAsync(long chatId, int messageId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _pinnedMessages.Enqueue((chatId, messageId));
            return Task.CompletedTask;
        }

        public Task SendChatActionAsync(long chatId, int messageThreadId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _sentChatActions.Enqueue((chatId, messageThreadId));
            return Task.CompletedTask;
        }
    }

    internal sealed class StaticBiomedicalEvidenceProvider : IBiomedicalEvidenceProvider
    {
        private readonly IOutboundPhiQueryFirewall _firewall;
        private readonly IReadOnlyList<EvidenceChunk> _chunks;
        private readonly ConcurrentQueue<BiomedicalEvidenceQuery> _capturedQueries = new();

        public StaticBiomedicalEvidenceProvider(
            TimeProvider timeProvider,
            IOutboundPhiQueryFirewall? firewall = null,
            IReadOnlyList<EvidenceChunk>? chunks = null)
        {
            ArgumentNullException.ThrowIfNull(timeProvider);
            _firewall = firewall ?? new OutboundPhiQueryFirewall();
            _chunks = chunks ?? [CreateVerifiedChunk(
            EvidenceTier.PracticeGuideline,
            "KDIGO",
            "PMID:38490803",
            "KDIGO 2024 Clinical Practice Guideline for the Evaluation and Management of Chronic Kidney Disease",
            2024,
            "Chapter 1: Renal and Metabolic Assessment",
            "Evaluate eGFR using validated age-appropriate equations (2021 race-free CKD-EPI in adults >= 18y; Bedside Schwartz in children < 18y) alongside longitudinal trends and pre-analytical assay interferences.",
            timeProvider.GetUtcNow())];
        }

        public string ProviderName => "SyntheticConsensusGrounding";

        public EvidenceTier Tier => EvidenceTier.PracticeGuideline;

        public IReadOnlyList<BiomedicalEvidenceQuery> CapturedQueries => _capturedQueries.ToArray();

        public IReadOnlyList<EvidenceChunk> ConfiguredChunks => _chunks;

        public Task<IReadOnlyList<EvidenceChunk>> SearchAsync(BiomedicalEvidenceQuery query, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            BiomedicalEvidenceQuery safeQuery = _firewall.EnforceAndNormalize(query);
            _capturedQueries.Enqueue(safeQuery);
            return Task.FromResult<IReadOnlyList<EvidenceChunk>>(
                EvidenceHierarchyRanker.RankAndDeduplicate(_chunks, safeQuery.IsPediatricContext, safeQuery.MaxChunks));
        }

        public static EvidenceChunk CreateVerifiedChunk(
            EvidenceTier tier,
            string provider,
            string canonicalExternalId,
            string title,
            int publicationYear,
            string sectionHeading,
            string verbatimExcerpt,
            DateTimeOffset fetchedAtUtc,
            bool spontaneousSignalOnly = false)
        {
            string normalized = EvidenceProvenanceHasher.NormalizeVerbatimText(verbatimExcerpt);
            string sha256 = EvidenceProvenanceHasher.ComputeSha256Hex(normalized);
            Guid sourceId = EvidenceProvenanceHasher.CreateDeterministicSourceId(provider, canonicalExternalId);
            Guid chunkId = EvidenceProvenanceHasher.CreateDeterministicChunkId(provider, canonicalExternalId, sectionHeading, sha256);

            return new EvidenceChunk(
                ChunkId: chunkId,
                SourceId: sourceId,
                Tier: tier,
                Provider: provider,
                CanonicalExternalId: canonicalExternalId,
                Title: title,
                PublicationYear: publicationYear,
                SectionHeading: sectionHeading,
                VerbatimExcerpt: normalized,
                ChunkSha256Hex: sha256,
                FetchedAtUtc: fetchedAtUtc,
                SpontaneousReportingSignalOnly: spontaneousSignalOnly);
        }
    }

    internal sealed class ScriptedCopilotAgentTransport : ICopilotAgentTransport, IDisposable
    {
        private readonly Func<AgentTurnRequest, CancellationToken, Task<object>> _handler;
        private readonly ConcurrentQueue<AgentTurnRequest> _requests = new();

        public ScriptedCopilotAgentTransport(Func<AgentTurnRequest, CancellationToken, Task<object>> handler)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public IReadOnlyList<AgentTurnRequest> CapturedRequests => _requests.ToArray();

        public void Dispose()
        {
            // Stateless in-memory test transport.
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public async Task<TResponse> ExecuteStructuredTurnAsync<TResponse>(AgentTurnRequest request, CancellationToken ct)
            where TResponse : class
        {
            ArgumentNullException.ThrowIfNull(request);
            ct.ThrowIfCancellationRequested();
            _requests.Enqueue(request);
            object response = await _handler(request, ct).ConfigureAwait(false);
            return (TResponse)response;
        }

        public static async Task<TResult?> InvokeAllowedToolAsync<TResult>(
            AgentTurnRequest request,
            string toolName,
            IDictionary<string, object?>? arguments = null,
            CancellationToken ct = default)
        {
            AIFunction tool = request.AllowedTools.First(t => string.Equals(t.Name, toolName, StringComparison.Ordinal));
            AIFunctionArguments aiArgs = arguments is null ? new AIFunctionArguments(StringComparer.Ordinal) : new AIFunctionArguments(arguments, StringComparer.Ordinal);
            object? raw = await tool.InvokeAsync(aiArgs, ct).ConfigureAwait(false);
            if (raw is null)
            {
                return default;
            }

            if (raw is TResult typed)
            {
                return typed;
            }

            if (raw is System.Text.Json.JsonElement element)
            {
                return element.ValueKind == System.Text.Json.JsonValueKind.Null
                    ? default
                    : System.Text.Json.JsonSerializer.Deserialize<TResult>(element.GetRawText(), tool.JsonSerializerOptions);
            }

            System.Text.Json.JsonElement serialized = System.Text.Json.JsonSerializer.SerializeToElement(raw, tool.JsonSerializerOptions);
            return System.Text.Json.JsonSerializer.Deserialize<TResult>(serialized.GetRawText(), tool.JsonSerializerOptions);
        }

        public static ScriptedCopilotAgentTransport CreateDefaultGroundedTransport(
            StaticBiomedicalEvidenceProvider evidenceProvider,
            TimeProvider timeProvider) =>
            new((req, ct) => DispatchDefaultRoleAsync(req, evidenceProvider, timeProvider, ct));

        public static async Task<object> DispatchDefaultRoleAsync(
            AgentTurnRequest req,
            StaticBiomedicalEvidenceProvider evidenceProvider,
            TimeProvider timeProvider,
            CancellationToken ct)
        {
            string locale = LanguageMirroringService.NormalizeLocale(req.TargetLocale);
            return req.Role switch
            {
                AgentRoleKind.ClinicalTriageRouter => new ClinicalTriagePlanDto(false, null, [], false, null, [ClinicalSpecialistKind.EndocrinologyMetabolic], ["chronic kidney disease eGFR KDIGO guideline"]),
                AgentRoleKind.ClinicalLabAnalyst => new LabAnalystReportDto([], [], [], ["Deterministic ClinicalEngine baseline evaluated."], ["fasting plasma glucose reference interval"]),
                AgentRoleKind.SpecialistEndocrinology or AgentRoleKind.SpecialistGastroenterology or AgentRoleKind.SpecialistDermatology or AgentRoleKind.SpecialistPediatrics =>
                    new SpecialistOpinionDto(ClinicalSpecialistKind.EndocrinologyMetabolic, ["Aligned with KDIGO and CALIPER intervals."], [], [], [], [evidenceProvider.ConfiguredChunks[0].ChunkId], [LocalizedQuestion(locale)]),
                AgentRoleKind.ClinicalSynthesis => BuildDefaultGroundedClinicalAdvice(evidenceProvider.ConfiguredChunks[0], locale, req.ScrubbedUserPrompt),
                AgentRoleKind.ClinicalEntailmentVerifier => new EntailmentVerdictDto(VerdictDecision.Allow, true, true, true, true, [], []),
                AgentRoleKind.ClinicalVisionIntake => new ClinicalVisionIntakeResultDto(
                    ClinicalVisionImageKind.PhysicalFindingOrSkin,
                    "Localized erythematous papular skin eruption on facial skin without mucosal blistering or gross angioedema; 2D ambient lighting limits induration assessment.",
                    HasVisibleUrgentWarningSign: false),
                AgentRoleKind.PersonalTrainerCoach => await BuildDefaultTrainerDraftViaToolsAsync(req, locale, timeProvider, ct).ConfigureAwait(false),
                AgentRoleKind.PersonalTrainerSafetyVerifier => new TrainerSafetyVerdictDto(VerdictDecision.Allow, true, true, true, true, true, true, true, [], []),
                _ => throw new InvalidOperationException($"Unexpected role {req.Role} in test transport."),
            };
        }

        private static GroundedClinicalAdviceDto BuildDefaultGroundedClinicalAdvice(
            EvidenceChunk chunk,
            string locale,
            string scrubbedPrompt)
        {
            bool isPediatric = scrubbedPrompt.Contains("IsPediatric=True", StringComparison.OrdinalIgnoreCase);
            Guid claimId = UuidV7.NewUuidV7();
            string statement = LocalizedClinicalStatement(locale);

            return new GroundedClinicalAdviceDto(
                DetectedLocale: locale,
                EmergencyEscalationTriggered: false,
                EmergencyEscalationBanner: null,
                Claims:
                [
                    new ClinicalClaimDto(
                    ClaimId: claimId,
                    Section: ClinicalAdviceSection.Labs,
                    Kind: ClinicalClaimKind.GuidelineRecommendation,
                    Statement: statement,
                    LabObservationIds: [],
                    CalculationProvenanceIds: [],
                    EvidenceChunkIds: [chunk.ChunkId],
                    Citations: [new EvidenceCitationDto(chunk.SourceId, chunk.ChunkId, chunk.Tier, chunk.CanonicalExternalId, chunk.Title)]),
                ],
                ClarifyingQuestions: [LocalizedQuestion(locale)],
                DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer(locale, isPediatric));
        }

        private static string LocalizedClinicalStatement(string locale) =>
            locale switch
            {
                LanguageMirroringService.EnglishLocale =>
                    "Renal and metabolic laboratory markers were evaluated against verified age-adjusted reference intervals without acute decompensation.",
                LanguageMirroringService.RussianLocale =>
                    "Лабораторные показатели почек и обмена веществ оценены по проверенным возрастным референсным интервалам без признаков острой декомпенсации.",
                LanguageMirroringService.CzechLocale =>
                    "Laboratorní ukazatele ledvin a metabolismu byly vyhodnoceny podle ověřených věkových referenčních mezí bez známek akutního selhání.",
                LanguageMirroringService.UkrainianLocale =>
                    "Лабораторні показники нирок і обміну речовин оцінено за перевіреними віковими референсними інтервалами без ознак гострої декомпенсації.",
                LanguageMirroringService.GermanLocale =>
                    "Nieren- und Stoffwechselmarker wurden anhand altersangepasster Referenzbereiche geprüft und zeigen keine akute Dekompensation.",
                LanguageMirroringService.SpanishLocale =>
                    "Los marcadores renales y metabólicos se revisaron conforme a intervalos de referencia ajustados por edad sin signos de descompensación aguda.",
                LanguageMirroringService.FrenchLocale =>
                    "Les marqueurs rénaux et métaboliques ont été contrôlés selon les intervalles de référence adaptés à l'âge sans décompensation aiguë.",
                LanguageMirroringService.PolishLocale =>
                    "Wskaźniki nerkowe i metaboliczne oceniono względem zakresów referencyjnych dostosowanych do wieku bez cech ostrej dekompensacji.",
                LanguageMirroringService.ItalianLocale =>
                    "I marcatori renali e metabolici sono stati controllati rispetto agli intervalli di riferimento per età senza scompenso acuto.",
                LanguageMirroringService.PortugueseLocale =>
                    "Os marcadores renais e metabólicos foram avaliados segundo intervalos de referência ajustados à idade sem sinais de descompensação aguda.",
                _ =>
                    $"KDIGO eGFR / CALIPER [{locale}]: Creatinin, TSH, HbA1c — status stabil.",
            };

        private static readonly string[] _defaultEquipmentAllowlist = ["barbell_rack", "dumbbells"];

        private static async Task<PersonalTrainerAgentDraftDto> BuildDefaultTrainerDraftViaToolsAsync(
            AgentTurnRequest req,
            string locale,
            TimeProvider timeProvider,
            CancellationToken ct)
        {
            string userMessage = ExtractTrainerUserMessageLine(req.ScrubbedUserPrompt);
            TrainingGoalDto? goal = await InvokeAllowedToolAsync<TrainingGoalDto>(req, "get_active_training_goal", null, ct).ConfigureAwait(false);
            ReadOnlyMedicalTrainingProfileDto medical = (await InvokeAllowedToolAsync<ReadOnlyMedicalTrainingProfileDto>(
                req,
                "get_readonly_medical_training_profile",
                null,
                ct).ConfigureAwait(false))!;
            bool isYouth = medical.IsPediatricYouthAthlete;

            if (IsConversationalGoalRequest(userMessage))
            {
                goal = await InvokeAllowedToolAsync<TrainingGoalDto>(
                    req,
                    "set_training_goal",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["goalType"] = TrainingGoalType.Hypertrophy,
                        ["targetSummary"] = userMessage,
                        ["daysPerWeek"] = 4,
                        ["sessionMinutes"] = 60,
                        ["availableEquipment"] = _defaultEquipmentAllowlist,
                        ["targetWeightKg"] = null,
                    },
                    ct).ConfigureAwait(false);

                if (!RequestsRoutinePrescription(userMessage))
                {
                    return new PersonalTrainerAgentDraftDto(
                        TargetLocale: locale,
                        CoachingMessageLocalized: LocalizedGoalSavedMessage(locale),
                        ProposedRoutine: null,
                        DisclaimerText: SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, isYouth));
                }
            }

            TrainingDiaryAnalysisDto diary = (await InvokeAllowedToolAsync<TrainingDiaryAnalysisDto>(
                req,
                "get_training_diary_analysis",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["lookbackDays"] = 28 },
                ct).ConfigureAwait(false))!;

            return BuildRoutineTrainerDraft(locale, timeProvider, goal, medical, diary);
        }

        private static PersonalTrainerAgentDraftDto BuildRoutineTrainerDraft(
            string locale,
            TimeProvider timeProvider,
            TrainingGoalDto? goal,
            ReadOnlyMedicalTrainingProfileDto medical,
            TrainingDiaryAnalysisDto diary)
        {
            bool isYouth = medical.IsPediatricYouthAthlete;
            DateTimeOffset nowUtc = timeProvider.GetUtcNow();
            Guid routineId = UuidV7.NewUuidV7(nowUtc);
            Guid goalId = goal?.GoalId ?? UuidV7.NewUuidV7(nowUtc);

            HashSet<string> blockedVectors = medical.ActiveInjuriesAndPainHistory
                .SelectMany(static c => c.ContraindicatedVectorsUnmodified)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool hingeBlocked = blockedVectors.Contains("hinge") || blockedVectors.Contains("romanian_deadlift");

            (string coachMsg, string title, string dayTitle, string exName, string cue, string note) = LocalizedTrainerStrings(locale, hingeBlocked);
            decimal defaultLoad = hingeBlocked ? 50.0m : 82.5m;
            var exercise = new PrescribedExerciseDto(
                ExerciseCode: hingeBlocked ? "seated_cable_row" : "romanian_deadlift",
                LocalizedDisplayName: exName,
                MovementPattern: hingeBlocked ? "horizontal_pull" : "hinge",
                Sets: 3,
                TargetRepsMin: 8,
                TargetRepsMax: 10,
                TargetLoadKg: isYouth && medical.ChronologicalAgeYears < 7 ? null : defaultLoad,
                TargetRpe: 7.5m,
                TargetRir: 2,
                RestSeconds: 120,
                CoachingAndSafetyCueLocalized: cue);

            var proposal = new TrainingRoutineProposalDto(
                RoutineId: routineId,
                GoalId: goalId,
                Title: title,
                BasedOnDiaryThroughUtc: diary.BasedOnDiaryThroughUtc,
                AnalyzedSessionCount: diary.AnalyzedSessionCount,
                ExertionalRedFlagStopTriggered: false,
                ExertionalRedFlagEscalationMessage: null,
                AppliedMedicalConstraintNotes: [note],
                WorkoutDays: [new PrescribedWorkoutDayDto(1, dayTitle, [exercise])],
                CalculationProvenanceIds: [diary.CalculationProvenanceIds[0]],
                EvidenceCitations: [],
                UserLanguageTag: locale);

            return new PersonalTrainerAgentDraftDto(
                TargetLocale: locale,
                CoachingMessageLocalized: coachMsg,
                ProposedRoutine: proposal,
                DisclaimerText: SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, isYouth));
        }

        private static string ExtractTrainerUserMessageLine(string scrubbedPrompt)
        {
            const string marker = "UserMessage: ";
            int idx = scrubbedPrompt.IndexOf(marker, StringComparison.Ordinal);
            if (idx < 0)
            {
                return scrubbedPrompt.Trim();
            }

            string tail = scrubbedPrompt[(idx + marker.Length)..];
            int nl = tail.IndexOf('\n', StringComparison.Ordinal);
            return (nl >= 0 ? tail[..nl] : tail).Trim();
        }

        private static bool IsConversationalGoalRequest(string userMessage) =>
            userMessage.Contains("training goal", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("my goal is", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("цель тренировок", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("моя цель", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("tréninkový cíl", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("můj cíl", StringComparison.OrdinalIgnoreCase);

        private static bool RequestsRoutinePrescription(string userMessage) =>
            userMessage.Contains("routine", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("программ", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("план", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("rozpis", StringComparison.OrdinalIgnoreCase)
            || userMessage.Contains("tréninkový blok", StringComparison.OrdinalIgnoreCase);

        private static string LocalizedGoalSavedMessage(string locale) =>
            locale switch
            {
                LanguageMirroringService.EnglishLocale =>
                    "Training goal saved: hypertrophy, 4 sessions per week at 60 minutes using barbell rack and dumbbells. Ready to log workouts or build your routine.",
                LanguageMirroringService.RussianLocale =>
                    "Цель тренировок сохранена: гипертрофия, 4 тренировки в неделю по 60 минут (штанга и гантели). Готов записывать подходы или составить программу.",
                LanguageMirroringService.CzechLocale =>
                    "Tréninkový cíl byl uložen: hypertrofie, 4 tréninky týdně po 60 minutách (osa a jednoručky). Můžete zapisovat série nebo požádat o rozpis.",
                LanguageMirroringService.UkrainianLocale =>
                    "Мету тренувань збережено: гіпертрофія, 4 тренування на тиждень по 60 хвилин. Готовий записувати підходи або скласти план.",
                LanguageMirroringService.GermanLocale =>
                    "Trainingsziel gespeichert: Hypertrophie, 4 Einheiten pro Woche zu je 60 Minuten. Bereit für das Trainingstagebuch oder den Trainingsplan.",
                LanguageMirroringService.SpanishLocale =>
                    "Objetivo de entrenamiento guardado: hipertrofia, 4 sesiones semanales de 60 minutos. Listo para registrar series o preparar la rutina.",
                LanguageMirroringService.FrenchLocale =>
                    "Objectif d'entraînement enregistré : hypertrophie, 4 séances hebdomadaires de 60 minutes. Prêt à suivre vos séries ou établir le plan.",
                LanguageMirroringService.PolishLocale =>
                    "Cel treningowy zapisany: hipertrofia, 4 sesje tygodniowo po 60 minut. Gotowy do zapisu serii lub ułożenia planu.",
                LanguageMirroringService.ItalianLocale =>
                    "Obiettivo di allenamento salvato: ipertrofia, 4 sedute settimanali da 60 minuti. Pronto a registrare le serie o creare la scheda.",
                LanguageMirroringService.PortugueseLocale =>
                    "Objetivo de treino guardado: hipertrofia, 4 sessões semanais de 60 minutos. Pronto para registar séries ou montar o plano.",
                _ =>
                    $"[{locale}] Hypertrophia 4x60 min — status salvat.",
            };

        private static string LocalizedQuestion(string locale) =>
            locale switch
            {
                LanguageMirroringService.EnglishLocale =>
                    "Which additional symptoms or active supplements should we review with your physician at your next visit?",
                LanguageMirroringService.RussianLocale =>
                    "Какие дополнительные симптомы или принимаемые добавки стоит обсудить на очном приёме у врача?",
                LanguageMirroringService.CzechLocale =>
                    "Jaké další příznaky nebo užívané doplňky stravy je vhodné probrat při osobní návštěvě lékaře?",
                LanguageMirroringService.UkrainianLocale =>
                    "Які додаткові симптоми або добавки варто обговорити на очному прийомі у лікаря?",
                LanguageMirroringService.GermanLocale =>
                    "Welche weiteren Symptome oder Nahrungsergänzungsmittel bestehen aktuell für das nächste Arztgespräch?",
                LanguageMirroringService.SpanishLocale =>
                    "¿Qué síntomas adicionales o suplementos activos conviene revisar en la próxima consulta médica?",
                LanguageMirroringService.FrenchLocale =>
                    "Quels symptômes supplémentaires ou compléments actifs souhaitez-vous aborder lors de la consultation médicale ?",
                LanguageMirroringService.PolishLocale =>
                    "Jakie dodatkowe objawy lub przyjmowane suplementy warto omówić podczas wizyty lekarskiej?",
                LanguageMirroringService.ItalianLocale =>
                    "Quali ulteriori sintomi o integratori attivi desidera approfondire alla prossima visita medica?",
                LanguageMirroringService.PortugueseLocale =>
                    "Quais sintomas adicionais ou suplementos em uso devem ser revistos na próxima consulta médica?",
                _ =>
                    $"[{locale}] Symptoma / supplementa?",
            };

        private static (string CoachMsg, string Title, string DayTitle, string ExName, string Cue, string Note) LocalizedTrainerStrings(string locale, bool hingeBlocked) =>
            locale switch
            {
                LanguageMirroringService.EnglishLocale => (
                    "Your training diary shows steady progression; load is calibrated to your medical safety profile.",
                    "Posterior Chain Progression Block",
                    "Day 1 — Hinge & Core Stability",
                    hingeBlocked ? "Seated Cable Row" : "Romanian Deadlift",
                    "Maintain a neutral spine and pain-free eccentric control.",
                    "Applied read-only medical profile checks and <= 15% weekly volume progression cap."),
                LanguageMirroringService.RussianLocale => (
                    "Прогресс по дневнику стабилен, нагрузка скорректирована с учётом медицинского профиля.",
                    "Силовой цикл задней цепи",
                    "День 1 — Тяговый акцент и корпус",
                    hingeBlocked ? "Тяга горизонтального блока" : "Румынская тяга",
                    "Держите нейтральную спину и контролируйте эксцентрическую фазу без боли.",
                    "Учтены ортопедические ограничения и плавный лимит недельного тоннажа."),
                LanguageMirroringService.CzechLocale => (
                    "Tréninkový deník ukazuje plynulý posun, zátěž je upravena podle zdravotního profilu.",
                    "Silový blok zadního řetězce",
                    "Den 1 — Tahový vzor a střed těla",
                    hingeBlocked ? "Přítahy spodní kladky" : "Rumunský mrtvý tah",
                    "Udržujte neutrální páteř a plynulou kontrolu pohybu bez bolesti.",
                    "Zohledněna ortopedická omezení a bezpečný limit týdenního objemu."),
                LanguageMirroringService.UkrainianLocale => (
                    "Щоденник тренувань показує стабільний прогрес, навантаження узгоджено з медичним профілем.",
                    "Силовий блок заднього ланцюга",
                    "День 1 — Тяговий акцент і кор",
                    hingeBlocked ? "Тяга горизонтального блока" : "Румунська тяга",
                    "Тримайте нейтральну спину та контрольовану ексцентричну фазу без болю.",
                    "Враховано ортопедичні обмеження та ліміт тижневого обсягу <= 15%."),
                LanguageMirroringService.GermanLocale => (
                    "Das Trainingstagebuch zeigt stetigen Fortschritt; die Belastung ist an das medizinische Sicherheitsprofil angepasst.",
                    "Kraftblock Hintere Kette",
                    "Tag 1 — Hüftstreckung und Rumpfstabilität",
                    hingeBlocked ? "Sitzendes Kabelrudern" : "Rumänisches Kreuzheben",
                    "Neutrale Wirbelsäule halten und schmerzfreie exzentrische Kontrolle sichern.",
                    "Medizinisches Sicherheitsprofil und <= 15% Wochenvolumen-Limit berücksichtigt."),
                _ => LocalizedRomanceOrFallbackTrainerStrings(locale, hingeBlocked),
            };

        private static (string CoachMsg, string Title, string DayTitle, string ExName, string Cue, string Note) LocalizedRomanceOrFallbackTrainerStrings(string locale, bool hingeBlocked) =>
            locale switch
            {
                LanguageMirroringService.SpanishLocale => (
                    "El diario de entrenamiento muestra progresión constante; la carga respeta el perfil médico de seguridad.",
                    "Bloque de Fuerza de Cadena Posterior",
                    "Día 1 — Bisagra de cadera y estabilidad central",
                    hingeBlocked ? "Remo sentado en polea" : "Peso muerto rumano",
                    "Mantenga columna neutra y control excéntrico libre de dolor.",
                    "Aplicados controles médicos de solo lectura y límite semanal <= 15%."),
                LanguageMirroringService.FrenchLocale => (
                    "Le journal d'entraînement montre une progression régulière ; la charge respecte le profil médical.",
                    "Cycle de Force Chaîne Postérieure",
                    "Jour 1 — Charnière de hanche et gainage",
                    hingeBlocked ? "Tirage horizontal assis" : "Soulevé de terre roumain",
                    "Gardez le rachis neutre et un contrôle excentrique sans douleur.",
                    "Contraintes médicales en lecture seule et plafond hebdomadaire <= 15% appliqués."),
                LanguageMirroringService.PolishLocale => (
                    "Dziennik treningowy wskazuje stabilną progresję; obciążenie dopasowano do profilu medycznego.",
                    "Blok Siłowy Taśmy Tylnej",
                    "Dzień 1 — Hip hinge i stabilizacja tułowia",
                    hingeBlocked ? "Przyciąganie linki wyciągu" : "Martwy ciąg rumuński",
                    "Utrzymuj neutralny kręgosłup i bezbolesną fazę ekscentryczną.",
                    "Uwzględniono profil medyczny oraz limit tygodniowej objętości <= 15%."),
                LanguageMirroringService.ItalianLocale => (
                    "Il diario di allenamento mostra una progressione costante; il carico rispetta il profilo medico.",
                    "Blocco Forza Catena Posteriore",
                    "Giorno 1 — Hip hinge e stabilità del core",
                    hingeBlocked ? "Pulley basso seduto" : "Stacco rumeno",
                    "Mantenere colonna neutra e controllo eccentrico senza dolore.",
                    "Applicati vincoli medici in sola lettura e limite settimanale <= 15%."),
                LanguageMirroringService.PortugueseLocale => (
                    "O diário de treino mostra progressão consistente; a carga respeita o perfil médico de segurança.",
                    "Bloco de Força da Cadeia Posterior",
                    "Dia 1 — Dobradiça de anca e estabilidade do core",
                    hingeBlocked ? "Remada baixa sentado" : "Levantamento terra romeno",
                    "Mantenha coluna neutra e controlo excêntrico sem dor.",
                    "Aplicadas restrições médicas de leitura e limite semanal <= 15%."),
                _ => (
                    $"[{locale}] Progressio stabilis (RPE <= 8.0, RIR >= 2).",
                    $"[{locale}] Bloc Posterior",
                    $"[{locale}] 1 — Hinge",
                    hingeBlocked ? "Cable Row" : "RDL",
                    $"[{locale}] Spina neutralis.",
                    $"[{locale}] Limite <= 15%."),
            };
    }

    internal sealed record CapturedLogEntry(
        string Category,
        LogLevel Level,
        EventId EventId,
        string Message,
        Exception? Exception,
        IReadOnlyList<string> Scopes);

    internal sealed class RecordingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<CapturedLogEntry> _entries = new();

        public IReadOnlyList<CapturedLogEntry> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) =>
            new RecordingLogger(categoryName, _entries);

        public void Dispose()
        {
            // In-memory test sink requires no unmanaged teardown.
        }

        private sealed class RecordingLogger(
            string categoryName,
            ConcurrentQueue<CapturedLogEntry> entries) : ILogger
        {
            private readonly AsyncLocal<ScopeNode?> _currentScope = new();

            public IDisposable BeginScope<TState>(TState state)
                where TState : notnull
            {
                ScopeNode? parent = _currentScope.Value;
                var next = new ScopeNode(state.ToString() ?? string.Empty, parent, _currentScope);
                _currentScope.Value = next;
                return next;
            }

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);
                List<string> scopes = [];
                for (ScopeNode? node = _currentScope.Value; node is not null; node = node.Parent)
                {
                    scopes.Add(node.Text);
                }

                scopes.Reverse();
                entries.Enqueue(new CapturedLogEntry(
                    categoryName,
                    logLevel,
                    eventId,
                    formatter(state, exception),
                    exception,
                    scopes));
            }

            private sealed class ScopeNode(
                string text,
                ScopeNode? parent,
                AsyncLocal<ScopeNode?> slot) : IDisposable
            {
                public string Text { get; } = text;

                public ScopeNode? Parent { get; } = parent;

                public void Dispose() => slot.Value = Parent;
            }
        }
    }

    internal static class EmojiToneGuard
    {
        public static void AssertZeroEmojis(string? text, string context)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            foreach (char ch in text)
            {
                Assert.False(
                    char.IsSurrogate(ch),
                    $"ADR-012 Zero-Emoji violation in {context}: UTF-16 surrogate code unit U+{(int)ch:X4} detected in '{text}'.");
            }

            foreach (Rune rune in text.EnumerateRunes())
            {
                bool isEmojiOrDingbat = rune.Value is (>= 0x1F000 and <= 0x1FAFF)
                    or (>= 0x2600 and <= 0x27BF)
                    or (>= 0x2300 and <= 0x23FF)
                    or 0xFE0E
                    or 0xFE0F
                    or 0x200D
                    or 0x20E3;

                Assert.False(
                    isEmojiOrDingbat,
                    $"ADR-012 Zero-Emoji violation in {context}: Unicode symbol U+{rune.Value:X4} detected in '{text}'.");
            }
        }

        public static void AssertAllTransportOutputsEmojiFree(FakeTelegramBotTransport transport)
        {
            ArgumentNullException.ThrowIfNull(transport);

            foreach ((long _, int threadId, string title) in transport.CreatedForumTopics)
            {
                AssertZeroEmojis(title, $"ForumTopic[#{threadId}].Title");
            }

            foreach (SentBotTextRecord msg in transport.SentTexts)
            {
                AssertZeroEmojis(msg.Text, $"SentText[id={msg.MessageId}, thread={msg.MessageThreadId}]");
                AssertButtonsEmojiFree(msg.InlineKeyboard, $"SentText[id={msg.MessageId}].InlineKeyboard");
            }

            foreach (SentBotTextRecord edited in transport.EditedTexts)
            {
                AssertZeroEmojis(edited.Text, $"EditedText[id={edited.MessageId}]");
                AssertButtonsEmojiFree(edited.InlineKeyboard, $"EditedText[id={edited.MessageId}].InlineKeyboard");
            }

            foreach (SentBotPhotoRecord photo in transport.SentPhotos)
            {
                AssertZeroEmojis(photo.Caption, $"SentPhoto[id={photo.MessageId}, file={photo.FileName}].Caption");
                AssertButtonsEmojiFree(photo.InlineKeyboard, $"SentPhoto[id={photo.MessageId}].InlineKeyboard");
            }
        }

        private static void AssertButtonsEmojiFree(
            IReadOnlyList<IReadOnlyList<BotInlineButton>>? keyboard,
            string context)
        {
            if (keyboard is null)
            {
                return;
            }

            foreach (BotInlineButton button in keyboard.SelectMany(static row => row))
            {
                AssertZeroEmojis(button.Text, $"{context}[cb={button.CallbackData}]");
            }
        }
    }

    internal static class SyntheticHospitalPdfBuilder
    {
        public static string BuildRuntimeMod11CzechBirthNumber(int twoDigitYear, int monthCode, int dayCode, int threeDigitBase)
        {
            string sixPrefix = string.Create(CultureInfo.InvariantCulture, $"{twoDigitYear:D2}{monthCode:D2}{dayCode:D2}");
            string threeSerial = string.Create(CultureInfo.InvariantCulture, $"{threeDigitBase:D3}");
            long nineDigitPrefix = long.Parse(sixPrefix + threeSerial, CultureInfo.InvariantCulture);
            long rem = nineDigitPrefix % 11L;
            int checkDigit = rem == 10L ? 0 : (int)rem;
            string fourSuffix = string.Create(CultureInfo.InvariantCulture, $"{threeSerial}{checkDigit}");
            return string.Concat(sixPrefix, "/", fourSuffix);
        }

        public static byte[] BuildNestedDecodeParmsFlatePdfBytes(
            IReadOnlyList<string> logicalLines,
            bool decodeParmsBeforeFilter)
        {
            ArgumentNullException.ThrowIfNull(logicalLines);

            byte[] predictorEncoded = EncodePngPredictor12ContentRows(logicalLines);
            byte[] compressed = CompressWithZLib(predictorEncoded);
            string dictHeader = decodeParmsBeforeFilter
                ? string.Create(CultureInfo.InvariantCulture, $"1 0 obj\n<< /DecodeParms << /Columns 4 /Predictor 12 >> /Length {compressed.Length} /Filter /FlateDecode >>\nstream\n")
                : string.Create(CultureInfo.InvariantCulture, $"1 0 obj\n<< /Length {compressed.Length} /Filter /FlateDecode /DecodeParms << /Columns 4 /Predictor 12 >> >>\nstream\n");

            byte[] prefix = Encoding.Latin1.GetBytes("%PDF-1.7\n" + dictHeader);
            byte[] suffix = "\nendstream\nendobj\n%%EOF\n"u8.ToArray();

            using var fullPdf = new MemoryStream(prefix.Length + compressed.Length + suffix.Length);
            fullPdf.Write(prefix);
            fullPdf.Write(compressed);
            fullPdf.Write(suffix);
            return fullPdf.ToArray();
        }

        private static byte[] EncodePngPredictor12ContentRows(IReadOnlyList<string> logicalLines)
        {
            var contentBuilder = new StringBuilder(1024);
            contentBuilder.Append("BT\n/F1 10 Tf\n");
            int y = 760;
            foreach (string line in logicalLines)
            {
                contentBuilder.Append(CultureInfo.InvariantCulture, $"1 0 0 1 36 {y} Tm (");
                contentBuilder.Append(EscapePdfLiteralString(line));
                contentBuilder.Append(") Tj\n");
                y -= 16;
            }

            contentBuilder.Append("ET\n");
            byte[] rawUtf8Content = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(contentBuilder.ToString())];
            int paddedLen = ((rawUtf8Content.Length + 3) / 4) * 4;
            byte[] padded = new byte[paddedLen];
            Array.Fill(padded, (byte)' ');
            rawUtf8Content.CopyTo(padded, 0);

            const int columns = 4;
            int rows = padded.Length / columns;
            byte[] predictorEncoded = new byte[rows * (columns + 1)];
            byte[] prevRow = new byte[columns];
            for (int r = 0; r < rows; r++)
            {
                int dst = r * (columns + 1);
                int src = r * columns;
                predictorEncoded[dst] = 2;
                for (int c = 0; c < columns; c++)
                {
                    predictorEncoded[dst + 1 + c] = (byte)(padded[src + c] - prevRow[c]);
                    prevRow[c] = padded[src + c];
                }
            }

            return predictorEncoded;
        }

        private static byte[] CompressWithZLib(byte[] payload)
        {
            using var ms = new MemoryStream();
            using (var zlib = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                zlib.Write(payload, 0, payload.Length);
            }

            return ms.ToArray();
        }

        private static string EscapePdfLiteralString(string text) =>
            text
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("(", "\\(", StringComparison.Ordinal)
                .Replace(")", "\\)", StringComparison.Ordinal);
    }
}
