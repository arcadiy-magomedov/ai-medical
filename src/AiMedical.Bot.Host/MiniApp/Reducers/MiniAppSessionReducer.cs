using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.MiniApp.Projectors;
using AiMedical.Bot.Host.MiniApp.Relay;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Security;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Executes Two-Phase E2EE open-handshake authorization (<c>F2</c>, <c>F18</c>) and compartment-isolated state/intake reducers
/// (<c>F6</c>, <c>F9</c>, <c>F12</c>, <c>F14</c>) strictly inside the home-server SQLCipher trust boundary.
/// </summary>
internal sealed partial class MiniAppSessionReducer
{
    private readonly IControlPlaneRepository _controlPlane;
    private readonly SqliteMedicalVaultRepository _medicalVault;
    private readonly SqliteUiSessionRepository _uiSessionRepository;
    private readonly IBackgroundJobRepository _jobRepository;
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly ITelegramBotTransport _coordinatorTransport;
    private readonly IMiniAppRelayClient _relayClient;
    private readonly IOptions<TelegramOptions> _telegramOptions;
    private readonly LlmPromptPiiScrubber _piiScrubber;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, Guid> _mailboxOwnerCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _latestLaunchNonceByMailbox = new(StringComparer.Ordinal);

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Composition-root reducer binding SQLCipher vaults, control-plane, relay client, and Telegram transport.")]
    public MiniAppSessionReducer(
        IControlPlaneRepository controlPlane,
        SqliteMedicalVaultRepository medicalVault,
        SqliteUiSessionRepository uiSessionRepository,
        IBackgroundJobRepository jobRepository,
        SqlCipherConnectionFactory connectionFactory,
        ITelegramBotTransport coordinatorTransport,
        IMiniAppRelayClient relayClient,
        IOptions<TelegramOptions> telegramOptions,
        LlmPromptPiiScrubber piiScrubber,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(controlPlane);
        ArgumentNullException.ThrowIfNull(medicalVault);
        ArgumentNullException.ThrowIfNull(uiSessionRepository);
        ArgumentNullException.ThrowIfNull(jobRepository);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(coordinatorTransport);
        ArgumentNullException.ThrowIfNull(relayClient);
        ArgumentNullException.ThrowIfNull(telegramOptions);
        ArgumentNullException.ThrowIfNull(piiScrubber);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _controlPlane = controlPlane;
        _medicalVault = medicalVault;
        _uiSessionRepository = uiSessionRepository;
        _jobRepository = jobRepository;
        _connectionFactory = connectionFactory;
        _coordinatorTransport = coordinatorTransport;
        _relayClient = relayClient;
        _telegramOptions = telegramOptions;
        _piiScrubber = piiScrubber;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Registers a mailbox-to-account mapping in the in-memory fast lookup cache.
    /// </summary>
    public void CacheMailboxOwner(string mailboxId, Guid userId)
    {
        if (!string.IsNullOrWhiteSpace(mailboxId))
        {
            _mailboxOwnerCache[mailboxId] = userId;
        }
    }

    /// <summary>
    /// Processes a single inbound relay item (<c>open</c> control frame vs <c>event</c> interaction frame).
    /// </summary>
    public Task ProcessInboundItemAsync(RelayInboundItemDto item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        return string.Equals(item.Kind, "open", StringComparison.Ordinal)
            ? HandleOpenHandshakeAsync(item, ct)
            : HandleInteractionEventAsync(item, ct);
    }

    private async Task HandleOpenHandshakeAsync(RelayInboundItemDto item, CancellationToken ct)
    {
        if (item.OpenFrame is not { } openFrame || string.IsNullOrWhiteSpace(openFrame.LaunchNonceB64))
        {
            return;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        (AccountRecord? account, UiSessionRecord? session) = await ResolveSessionByMailboxAsync(item.MailboxId, ct)
            .ConfigureAwait(false);
        if (account is null || session is null)
        {
            await PublishUnauthorizedOpenAsync(item.MailboxId, openFrame.LaunchNonceB64, ct).ConfigureAwait(false);
            return;
        }

        OpenFramePlaintextDto? decrypted = TryDecryptOpenFrame(session, openFrame);
        if (decrypted is null)
        {
            await AuditAndRejectOpenAsync(account.UserId, null, session, openFrame.LaunchNonceB64, "aead_decrypt_failed", nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        (bool authorized, long tgUserId, string? rejectReason) = await VerifySessionIdentityAndAllowlistAsync(
            account, session, decrypted.RawTelegramInitData, nowUtc, ct).ConfigureAwait(false);
        if (!authorized)
        {
            await AuditAndRejectOpenAsync(account.UserId, tgUserId > 0 ? tgUserId : null, session, openFrame.LaunchNonceB64, rejectReason!, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        await BuildAndPublishAuthorizedSurfaceAsync(account, session, openFrame.LaunchNonceB64, ct)
            .ConfigureAwait(false);
    }

    private async Task BuildAndPublishAuthorizedSurfaceAsync(
        AccountRecord account,
        UiSessionRecord session,
        string launchNonceB64,
        CancellationToken ct)
    {
        PatientProfile? patient = await _medicalVault
            .GetPatientByIdAsync(account.UserId, session.PatientId, ct)
            .ConfigureAwait(false);
        UiSurfaceSpecDto? spec = JsonSerializer.Deserialize<UiSurfaceSpecDto>(session.SurfaceSpecJson);
        if (patient is null || patient.IsArchived || spec is null)
        {
            await PublishUnauthorizedOpenAsync(session.MailboxId, launchNonceB64, ct).ConfigureAwait(false);
            return;
        }

        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        PatientHeaderBadgeDto header = PatientHeaderBadgeFactory.Create(
            patient, age, session.TopicPurpose, account.PreferredLanguageTag);

        var envelope = new UiSurfaceEnvelopeDto(
            UiSessionId: session.UiSessionId,
            HeaderBadge: header,
            SurfaceSpec: spec,
            CurrentStateJson: session.CurrentStateJson,
            LastProcessedSeq: session.LastProcessedSeq,
            Status: session.Status);

        SurfaceFrameDto encryptedSurface = E2eeMiniAppCryptoCodec.EncryptSurfaceFrame(
            session.MailboxId, session.BootKeyB64, launchNonceB64, session.SurfaceRev, envelope);
        _latestLaunchNonceByMailbox[session.MailboxId] = launchNonceB64;

        await _relayClient
            .PublishSurfaceAsync(session.MailboxId, launchNonceB64, new RelaySurfacePublishRequestDto(true, encryptedSurface), ct)
            .ConfigureAwait(false);
    }

    private async Task<(bool Authorized, long TelegramUserId, string? RejectReason)> VerifySessionIdentityAndAllowlistAsync(
        AccountRecord account,
        UiSessionRecord session,
        string rawInitData,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (account.Status != AccountStatus.Active)
        {
            return (false, 0L, "account_not_active");
        }

        if (session.Status == UiSessionStatus.Revoked || nowUtc > session.ExpiresAtUtc)
        {
            return (false, 0L, "session_revoked_or_expired");
        }

        string? pinnedBotToken = await ResolvePinnedBotTokenAsync(account.UserId, session.AuthenticatingBotUserId, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(pinnedBotToken))
        {
            return (false, 0L, "pinned_bot_credential_unavailable");
        }

        TelegramInitDataVerificationResult initCheck = E2eeMiniAppCryptoCodec.VerifyTelegramInitData(
            rawInitData, pinnedBotToken, nowUtc, session.ExpiresAtUtc);
        if (!initCheck.IsValid)
        {
            return (false, initCheck.TelegramUserId, initCheck.RejectReason ?? "invalid_init_data");
        }

        (TelegramBindingRecord Binding, AccountRecord BoundAccount)? activeBinding = await _controlPlane
            .GetActiveBindingAsync(initCheck.TelegramUserId, session.TelegramChatId, ct)
            .ConfigureAwait(false);
        if (activeBinding is null
            || activeBinding.Value.BoundAccount.UserId != account.UserId
            || activeBinding.Value.BoundAccount.Status != AccountStatus.Active)
        {
            return (false, initCheck.TelegramUserId, "telegram_user_mismatch_or_unbound");
        }

        return (true, initCheck.TelegramUserId, null);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Managed bot token lookup failures must fail closed without crashing the relay worker.")]
    private async Task<string?> ResolvePinnedBotTokenAsync(
        Guid userId,
        long authenticatingBotUserId,
        CancellationToken ct)
    {
        if (authenticatingBotUserId == 0)
        {
            return _telegramOptions.Value.BotToken;
        }

        if (authenticatingBotUserId < 0)
        {
            return null;
        }

        IReadOnlyList<ManagedSpecialistBotRecord> bots = await _controlPlane
            .ListManagedSpecialistBotsAsync(userId, activeOnly: true, ct)
            .ConfigureAwait(false);
        bool ownedActive = bots.Any(b => b.ManagedBotUserId == authenticatingBotUserId && b.IsActive);
        if (!ownedActive)
        {
            return null;
        }

        try
        {
            return await _coordinatorTransport.GetManagedBotTokenAsync(authenticatingBotUserId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<(AccountRecord? Account, UiSessionRecord? Session)> ResolveSessionByMailboxAsync(
        string mailboxId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(mailboxId))
        {
            return (null, null);
        }

        if (_mailboxOwnerCache.TryGetValue(mailboxId, out Guid cachedUserId))
        {
            AccountRecord? cachedAccount = await _controlPlane.GetAccountByIdAsync(cachedUserId, ct).ConfigureAwait(false);
            if (cachedAccount is not null && File.Exists(_connectionFactory.KeyManager.GetUserMedicalDatabasePath(cachedUserId)))
            {
                UiSessionRecord? cachedSession = await _uiSessionRepository.GetByMailboxIdAsync(cachedUserId, mailboxId, ct).ConfigureAwait(false);
                if (cachedSession is not null)
                {
                    return (cachedAccount, cachedSession);
                }
            }
        }

        IReadOnlyList<AccountRecord> accounts = await _controlPlane.ListAccountsAsync(statusFilter: null, ct).ConfigureAwait(false);
        foreach (AccountRecord acc in accounts)
        {
            if (!File.Exists(_connectionFactory.KeyManager.GetUserMedicalDatabasePath(acc.UserId)))
            {
                continue;
            }

            UiSessionRecord? found = await _uiSessionRepository.GetByMailboxIdAsync(acc.UserId, mailboxId, ct).ConfigureAwait(false);
            if (found is not null)
            {
                _mailboxOwnerCache[mailboxId] = acc.UserId;
                return (acc, found);
            }
        }

        return (null, null);
    }

    private static OpenFramePlaintextDto? TryDecryptOpenFrame(UiSessionRecord session, OpenFrameDto frame)
    {
        try
        {
            return E2eeMiniAppCryptoCodec.DecryptOpenFrame(session.MailboxId, session.BootKeyB64, frame);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    private async Task AuditAndRejectOpenAsync(
        Guid userId,
        long? telegramUserId,
        UiSessionRecord session,
        string launchNonceB64,
        string reason,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        _ = await _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.UnauthorizedUpdateDropped,
                Outcome: SecurityAuditOutcome.Denied,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: userId,
                TelegramUserId: telegramUserId,
                TelegramChatId: session.TelegramChatId,
                MessageThreadId: session.MessageThreadId,
                DetailsJson: JsonSerializer.Serialize(new { surface = "mini_app_open", reason })),
            ct).ConfigureAwait(false);

        await PublishUnauthorizedOpenAsync(session.MailboxId, launchNonceB64, ct).ConfigureAwait(false);
    }

    private Task PublishUnauthorizedOpenAsync(string mailboxId, string launchNonceB64, CancellationToken ct) =>
        _relayClient.PublishSurfaceAsync(mailboxId, launchNonceB64, new RelaySurfacePublishRequestDto(false, null), ct);
}
