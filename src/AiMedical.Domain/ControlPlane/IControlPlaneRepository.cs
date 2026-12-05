using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Persistence port for the SQLCipher-encrypted <c>control.db</c> database managing accounts, single-use 32-byte SHA-256 invites,
/// private Telegram bindings, purpose-isolated topic routes, update deduplication, and append-only security audit events.
/// </summary>
public interface IControlPlaneRepository
{
    /// <summary>
    /// Reads the monotonic allowlist/revocation revision counter used for fast cache invalidation.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The current monotonic allowlist revision number (<c>&gt;= 1</c>).</returns>
    Task<long> GetAllowlistRevisionAsync(CancellationToken ct);

    /// <summary>
    /// Atomically provisions an account in <see cref="AccountStatus.PendingOnboarding"/> alongside its initial 32-byte SHA-256 invite.
    /// </summary>
    /// <param name="request">Account and invite provisioning parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="AccountRecord"/> and <see cref="OnboardingInviteRecord"/> pair.</returns>
    Task<(AccountRecord Account, OnboardingInviteRecord Invite)> CreateAccountWithInviteAsync(
        CreateAccountRequest request,
        CancellationToken ct);

    /// <summary>
    /// Retrieves a provisioned account by its canonical UUIDv7 identifier.
    /// </summary>
    /// <param name="userId">The tenant UUIDv7 identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="AccountRecord"/>, or <see langword="null"/> if not found.</returns>
    Task<AccountRecord?> GetAccountByIdAsync(Guid userId, CancellationToken ct);

    /// <summary>
    /// Lists provisioned accounts optionally filtered by <see cref="AccountStatus"/>.
    /// </summary>
    /// <param name="statusFilter">Optional status filter (<c>aimed user list --status</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered list of matching <see cref="AccountRecord"/> items.</returns>
    Task<IReadOnlyList<AccountRecord>> ListAccountsAsync(AccountStatus? statusFilter, CancellationToken ct);

    /// <summary>
    /// Atomically activates an onboarded account after the primary <c>Self</c> patient row is committed in <c>medical.db</c>,
    /// binding <c>(TelegramChatId, ClinicalMessageThreadId, TopicPurpose.Clinical)</c> in <c>topic_patient_routes</c>.
    /// </summary>
    /// <param name="request">Activation and initial clinical route parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The activated <see cref="AccountRecord"/> and bound primary clinical <see cref="TopicPatientRouteRecord"/>.</returns>
    Task<(AccountRecord Account, TopicPatientRouteRecord GeneralRoute)> ActivateAccountOnboardingAsync(
        ActivateAccountOnboardingRequest request,
        CancellationToken ct);

    /// <summary>
    /// Updates an account's lifecycle status (for example, <c>aimed user revoke</c> or suspension), revoking active bindings/invites when transitioning to <see cref="AccountStatus.Revoked"/> and incrementing <c>allowlist_revision</c>.
    /// </summary>
    /// <param name="userId">Target account UUIDv7 identifier.</param>
    /// <param name="newStatus">Target <see cref="AccountStatus"/>.</param>
    /// <param name="reason">Optional non-PHI administrative reason.</param>
    /// <param name="updatedAtUtc">UTC timestamp supplied by <see cref="TimeProvider"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="AccountRecord"/>.</returns>
    Task<AccountRecord> UpdateAccountStatusAsync(
        Guid userId,
        AccountStatus newStatus,
        string? reason,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Updates an account's persisted preferred BCP-47 language tag (<c>2..16</c> characters) in <c>control.db.accounts</c>
    /// so subsequent captionless document/photo uploads and slash commands mirror the user's active conversation language.
    /// </summary>
    /// <param name="userId">Target account UUIDv7 identifier.</param>
    /// <param name="preferredLanguageTag">Normalized BCP-47 language tag (<c>2..16</c> characters).</param>
    /// <param name="updatedAtUtc">UTC timestamp supplied by <see cref="TimeProvider"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated <see cref="AccountRecord"/>.</returns>
    Task<AccountRecord> UpdateAccountPreferredLanguageAsync(
        Guid userId,
        string preferredLanguageTag,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Invalidates any pending invites for <paramref name="userId"/> and issues a fresh single-use 32-byte SHA-256 invite within <c>[5, 1440]</c> minutes.
    /// </summary>
    /// <param name="userId">Target account UUIDv7 identifier.</param>
    /// <param name="inviteId">Canonical UUIDv7 identifier for the new invite.</param>
    /// <param name="tokenSha256">32-byte SHA-256 digest of the newly generated CSPRNG token.</param>
    /// <param name="ttlMinutes">Invite time-to-live in minutes (<c>5..1440</c>).</param>
    /// <param name="issuedAtUtc">UTC issuance timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The newly persisted <see cref="OnboardingInviteRecord"/>.</returns>
    Task<OnboardingInviteRecord> RegenerateInviteAsync(
        Guid userId,
        Guid inviteId,
        ReadOnlyMemory<byte> tokenSha256,
        int ttlMinutes,
        DateTimeOffset issuedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Atomically verifies a 32-byte SHA-256 invite digest using constant-time comparison and redeems it once for a private Telegram sender and chat.
    /// </summary>
    /// <param name="tokenSha256">32-byte SHA-256 digest computed from the candidate <c>/start &lt;token&gt;</c> payload.</param>
    /// <param name="bindingId">Canonical UUIDv7 identifier to assign if redemption succeeds.</param>
    /// <param name="telegramUserId">Positive Telegram sender ID.</param>
    /// <param name="telegramChatId">Positive private Telegram chat ID.</param>
    /// <param name="redeemedAtUtc">UTC redemption timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The atomic <see cref="InviteRedemptionResult"/>.</returns>
    Task<InviteRedemptionResult> RedeemInviteAtomicallyAsync(
        ReadOnlyMemory<byte> tokenSha256,
        Guid bindingId,
        long telegramUserId,
        long telegramChatId,
        DateTimeOffset redeemedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Silently burns an unconsumed onboarding invite token leaked in a non-private chat (<c>revoked_leaked_in_group</c>) and appends a <c>security_audit_events</c> row in one atomic transaction.
    /// </summary>
    /// <param name="tokenSha256">32-byte SHA-256 digest of the leaked token.</param>
    /// <param name="leakedByTelegramUserId">Optional Telegram user ID that posted the message.</param>
    /// <param name="leakedInTelegramChatId">Non-private Telegram chat ID where the token was observed.</param>
    /// <param name="revokedAtUtc">UTC revocation timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if a matching pending invite was found and burned; otherwise, <see langword="false"/>.</returns>
    Task<bool> RevokeGroupLeakedTokenAsync(
        ReadOnlyMemory<byte> tokenSha256,
        long? leakedByTelegramUserId,
        long leakedInTelegramChatId,
        DateTimeOffset revokedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Resolves an active <c>(TelegramUserId, TelegramChatId) -&gt; UserId</c> binding alongside its owning <see cref="AccountRecord"/>.
    /// </summary>
    /// <param name="telegramUserId">Positive Telegram sender user ID.</param>
    /// <param name="telegramChatId">Positive private Telegram chat ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The active binding and account pair, or <see langword="null"/> if unbound.</returns>
    Task<(TelegramBindingRecord Binding, AccountRecord Account)?> GetActiveBindingAsync(
        long telegramUserId,
        long telegramChatId,
        CancellationToken ct);

    /// <summary>
    /// Resolves the active <c>(TelegramChatId, MessageThreadId) -&gt; (UserId, PatientId, TopicPurpose)</c> route.
    /// </summary>
    /// <param name="telegramChatId">Positive private Telegram chat ID.</param>
    /// <param name="messageThreadId">Normalized thread ID (<c>0</c> for General; <c>&gt; 0</c> for Forum Topics).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The active <see cref="TopicPatientRouteRecord"/>, or <see langword="null"/> when unmapped.</returns>
    Task<TopicPatientRouteRecord?> ResolveActiveTopicRouteAsync(
        long telegramChatId,
        int messageThreadId,
        CancellationToken ct);

    /// <summary>
    /// Retrieves an existing topic route for a <c>(UserId, PatientId, TopicPurpose)</c> tuple.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="patientId">Target patient UUIDv7 identifier.</param>
    /// <param name="topicPurpose">Target topic purpose (<c>Clinical</c> or <c>PersonalTrainer</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="TopicPatientRouteRecord"/>, or <see langword="null"/> if none exists.</returns>
    Task<TopicPatientRouteRecord?> GetTopicRouteByPatientAndPurposeAsync(
        Guid userId,
        Guid patientId,
        TopicPurpose topicPurpose,
        CancellationToken ct);

    /// <summary>
    /// Lists all topic routes registered under <paramref name="userId"/>.
    /// </summary>
    /// <param name="userId">Owning account UUIDv7 identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>All topic routes owned by <paramref name="userId"/>.</returns>
    Task<IReadOnlyList<TopicPatientRouteRecord>> ListTopicRoutesByUserAsync(
        Guid userId,
        CancellationToken ct);

    /// <summary>
    /// Inserts or updates a purpose-isolated topic route after enforcing <c>MessageThreadId == 0</c> vs <c>&gt; 0</c> rules.
    /// </summary>
    /// <param name="request">Route upsert parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="TopicPatientRouteRecord"/>.</returns>
    Task<TopicPatientRouteRecord> UpsertTopicRouteAsync(
        UpsertTopicRouteRequest request,
        CancellationToken ct);

    /// <summary>
    /// Marks a topic route as <see cref="TopicRouteStatus.Archived"/>.
    /// </summary>
    /// <param name="routeId">Target route UUIDv7 identifier.</param>
    /// <param name="archivedAtUtc">UTC archival timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous archival operation.</returns>
    Task ArchiveTopicRouteAsync(
        Guid routeId,
        DateTimeOffset archivedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Atomically records a Telegram <c>update_id</c> for idempotent deduplication.
    /// </summary>
    /// <param name="updateId">Telegram <c>update_id</c>.</param>
    /// <param name="telegramChatId">Associated private Telegram chat ID.</param>
    /// <param name="receivedAtUtc">UTC receipt timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if the update was recorded for the first time; <see langword="false"/> if already processed.</returns>
    Task<bool> TryRecordProcessedUpdateAsync(
        long updateId,
        long telegramChatId,
        DateTimeOffset receivedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Prunes <c>processed_updates</c> rows older than <paramref name="cutoffUtc"/>.
    /// </summary>
    /// <param name="cutoffUtc">Retention cutoff timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number of pruned rows.</returns>
    Task<int> PruneProcessedUpdatesBeforeAsync(DateTimeOffset cutoffUtc, CancellationToken ct);

    /// <summary>
    /// Appends an immutable PHI-free event row to <c>control.db.security_audit_events</c>.
    /// </summary>
    /// <param name="auditEvent">The audit event payload to record.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The assigned <c>event_id</c>.</returns>
    Task<long> AppendSecurityAuditEventAsync(NewSecurityAuditEvent auditEvent, CancellationToken ct);

    /// <summary>
    /// Inserts or updates a managed specialist bot binding for a tenant account in <c>control.db.managed_specialist_bots</c>.
    /// </summary>
    /// <param name="request">Managed bot registration parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="ManagedSpecialistBotRecord"/>.</returns>
    Task<ManagedSpecialistBotRecord> UpsertManagedSpecialistBotAsync(
        UpsertManagedSpecialistBotRequest request,
        CancellationToken ct);

    /// <summary>
    /// Lists managed specialist bots registered in <c>control.db.managed_specialist_bots</c>.
    /// </summary>
    /// <param name="userId">Optional owning account UUIDv7 filter; <see langword="null"/> returns all accounts.</param>
    /// <param name="activeOnly">True to return only active managed bots.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered list of matching <see cref="ManagedSpecialistBotRecord"/> rows.</returns>
    Task<IReadOnlyList<ManagedSpecialistBotRecord>> ListManagedSpecialistBotsAsync(
        Guid? userId,
        bool activeOnly,
        CancellationToken ct);

    /// <summary>
    /// Retrieves a managed specialist bot binding by its Telegram bot user ID.
    /// </summary>
    /// <param name="managedBotUserId">Positive Telegram bot user ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching <see cref="ManagedSpecialistBotRecord"/>, or <see langword="null"/> if not registered.</returns>
    Task<ManagedSpecialistBotRecord?> GetManagedSpecialistBotByBotUserIdAsync(
        long managedBotUserId,
        CancellationToken ct);

    /// <summary>
    /// Inserts a durable relay envelope into <c>control.db.inbound_update_inbox</c> for an already-accepted update (<c>SPEC-11</c> H13).
    /// </summary>
    /// <param name="request">Inbox persistence payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The persisted <see cref="InboundUpdateInboxRecord"/>.</returns>
    Task<InboundUpdateInboxRecord> RecordInboundInboxAsync(
        EnqueueInboundInboxRequest request,
        CancellationToken ct);

    /// <summary>
    /// Lists pending <c>inbound_update_inbox</c> entries (<see cref="InboundInboxRelayStatus.AcceptedPendingDispatch"/>) in FIFO order for crash recovery.
    /// </summary>
    /// <param name="maxResults">Maximum rows to retrieve (<c>&gt; 0</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Ordered pending <see cref="InboundUpdateInboxRecord"/> rows.</returns>
    Task<IReadOnlyList<InboundUpdateInboxRecord>> ListPendingInboundInboxAsync(
        int maxResults,
        CancellationToken ct);

    /// <summary>
    /// Transitions an <c>inbound_update_inbox</c> row to <see cref="InboundInboxRelayStatus.Dispatched"/> or <see cref="InboundInboxRelayStatus.AbortedRevoked"/>.
    /// </summary>
    /// <param name="inboxId">Target inbox ID.</param>
    /// <param name="newStatus">Target <see cref="InboundInboxRelayStatus"/>.</param>
    /// <param name="updatedAtUtc">UTC update timestamp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous update.</returns>
    Task UpdateInboundInboxStatusAsync(
        long inboxId,
        InboundInboxRelayStatus newStatus,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct);

    /// <summary>
    /// Appends a single PHI-free operational or quality telemetry event to <c>control.db.telemetry_events</c>.
    /// </summary>
    /// <param name="telemetryEvent">Non-PHI telemetry event payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The assigned <c>telemetry_id</c>.</returns>
    Task<long> AppendTelemetryEventAsync(
        NewTelemetryEvent telemetryEvent,
        CancellationToken ct = default);

    /// <summary>
    /// Atomically appends a batch of PHI-free telemetry events to <c>control.db.telemetry_events</c> in a single transaction.
    /// </summary>
    /// <param name="telemetryEvents">Batch of non-PHI telemetry events.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task representing the asynchronous batch insert.</returns>
    Task AppendTelemetryEventsBatchAsync(
        IReadOnlyList<NewTelemetryEvent> telemetryEvents,
        CancellationToken ct = default);

    /// <summary>
    /// Queries PHI-free telemetry events recorded at or after <paramref name="sinceUtc"/> ordered chronologically.
    /// </summary>
    /// <param name="sinceUtc">Inclusive UTC lower bound.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Matching <see cref="TelemetryEventRecord"/> rows.</returns>
    Task<IReadOnlyList<TelemetryEventRecord>> ListTelemetryEventsSinceAsync(
        DateTimeOffset sinceUtc,
        CancellationToken ct = default);
}
