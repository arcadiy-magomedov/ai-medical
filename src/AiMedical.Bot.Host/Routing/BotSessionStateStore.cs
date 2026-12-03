using System.Collections.Concurrent;
using System.Security.Cryptography;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Storage.Pdf;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Thread-safe server-indexed callback token, dependant prompt, and rate-limiter store ensuring compact <c>&lt;= 64</c>-byte
/// Telegram <c>callback_data</c> envelopes with zero PHI serialized onto button payloads (<c>specs/04</c> Section 6.2 &amp; ADR-012).
/// </summary>
internal sealed class BotSessionStateStore
{
    private const int MaxFailedRedemptionsPerWindow = 5;
    private static readonly TimeSpan _redemptionRateWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan _stateExpiry = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(long ChatId, int ThreadId), DependantWizardState> _dependantWizards = new();
    private readonly ConcurrentDictionary<string, WorkoutSetCallbackTarget> _workoutSetTargets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(long ChatId, int ThreadId), PendingWorkoutMutationPrompt> _workoutMutationPrompts = new();
    private readonly ConcurrentDictionary<string, QuarantinedUploadContext> _quarantinedUploads = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, UnmappedTopicBindTarget> _unmappedTopicTargets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, List<DateTimeOffset>> _failedInviteAttemptsBySender = new();

    public static string NewToken8() =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    public bool IsInviteAttemptAllowed(long senderUserId, DateTimeOffset nowUtc)
    {
        List<DateTimeOffset> bucket = _failedInviteAttemptsBySender.GetOrAdd(senderUserId, static _ => []);
        lock (bucket)
        {
            DateTimeOffset cutoff = nowUtc - _redemptionRateWindow;
            bucket.RemoveAll(ts => ts < cutoff);
            return bucket.Count < MaxFailedRedemptionsPerWindow;
        }
    }

    public void RecordFailedInviteAttempt(long senderUserId, DateTimeOffset nowUtc)
    {
        List<DateTimeOffset> bucket = _failedInviteAttemptsBySender.GetOrAdd(senderUserId, static _ => []);
        lock (bucket)
        {
            DateTimeOffset cutoff = nowUtc - _redemptionRateWindow;
            bucket.RemoveAll(ts => ts < cutoff);
            bucket.Add(nowUtc);
        }
    }

    public DependantWizardState StartDependantWizard(
        long chatId,
        int threadId,
        string? prefilledName = null,
        DateOnly? prefilledDob = null,
        string? pendingQuarantineToken = null)
    {
        var state = new DependantWizardState
        {
            DisplayName = prefilledName,
            DateOfBirth = prefilledDob,
            PendingQuarantineToken = pendingQuarantineToken,
        };
        _dependantWizards[(chatId, threadId)] = state;
        return state;
    }

    public DependantWizardState? TryGetDependantWizard(long chatId, int threadId) =>
        _dependantWizards.TryGetValue((chatId, threadId), out DependantWizardState? state) ? state : null;

    public bool ClearDependantWizard(long chatId, int threadId) =>
        _dependantWizards.TryRemove((chatId, threadId), out _);

    public string RegisterWorkoutSetTarget(WorkoutSetCallbackTarget target)
    {
        string token = NewToken8();
        _workoutSetTargets[token] = target;
        return token;
    }

    public void AttachConfirmationMessageId(string token8, int confirmationMessageId)
    {
        if (_workoutSetTargets.TryGetValue(token8, out WorkoutSetCallbackTarget? existing))
        {
            _workoutSetTargets[token8] = existing with { ConfirmationMessageId = confirmationMessageId };
        }
    }

    public WorkoutSetCallbackTarget? TryGetWorkoutSetTarget(string token8, DateTimeOffset nowUtc)
    {
        if (!_workoutSetTargets.TryGetValue(token8, out WorkoutSetCallbackTarget? target))
        {
            return null;
        }

        if (target.ExpiresAtUtc <= nowUtc)
        {
            _workoutSetTargets.TryRemove(token8, out _);
            return null;
        }

        return target;
    }

    public void SetPendingWorkoutMutation(long chatId, int threadId, PendingWorkoutMutationPrompt prompt) =>
        _workoutMutationPrompts[(chatId, threadId)] = prompt;

    public PendingWorkoutMutationPrompt? TryGetPendingWorkoutMutation(long chatId, int threadId) =>
        _workoutMutationPrompts.TryGetValue((chatId, threadId), out PendingWorkoutMutationPrompt? prompt) ? prompt : null;

    public bool ClearPendingWorkoutMutation(long chatId, int threadId) =>
        _workoutMutationPrompts.TryRemove((chatId, threadId), out _);

    public string RegisterQuarantinedUpload(QuarantinedUploadContext context)
    {
        string token = NewToken8();
        _quarantinedUploads[token] = context;
        return token;
    }

    public QuarantinedUploadContext? TryGetQuarantinedUpload(string token8, DateTimeOffset nowUtc)
    {
        if (!_quarantinedUploads.TryGetValue(token8, out QuarantinedUploadContext? context))
        {
            return null;
        }

        if (context.ExpiresAtUtc <= nowUtc)
        {
            _quarantinedUploads.TryRemove(token8, out _);
            return null;
        }

        return context;
    }

    public bool RemoveQuarantinedUpload(string token8) =>
        _quarantinedUploads.TryRemove(token8, out _);

    public string RegisterUnmappedTopicBindTarget(Guid userId, long chatId, int threadId, Guid patientId, DateTimeOffset nowUtc)
    {
        string token = NewToken8();
        _unmappedTopicTargets[token] = new UnmappedTopicBindTarget(userId, chatId, threadId, patientId, nowUtc.Add(_stateExpiry));
        return token;
    }

    public UnmappedTopicBindTarget? TryConsumeUnmappedTopicBindTarget(string token8, DateTimeOffset nowUtc)
    {
        if (!_unmappedTopicTargets.TryRemove(token8, out UnmappedTopicBindTarget? target))
        {
            return null;
        }

        return target.ExpiresAtUtc > nowUtc ? target : null;
    }

    public void ClearAllWizardsForThread(long chatId, int threadId)
    {
        ClearDependantWizard(chatId, threadId);
        ClearPendingWorkoutMutation(chatId, threadId);
    }

    public static DateTimeOffset ComputeDefaultExpiry(DateTimeOffset nowUtc) =>
        nowUtc.Add(_stateExpiry);

    internal sealed class DependantWizardState
    {
        public string? DisplayName { get; set; }

        public DateOnly? DateOfBirth { get; set; }

        public SexAtBirth? SexAtBirth { get; set; }

        public string? PendingQuarantineToken { get; set; }
    }

    internal sealed record WorkoutSetCallbackTarget(
        Guid UserId,
        Guid PatientId,
        long ChatId,
        int MessageThreadId,
        int? ConfirmationMessageId,
        Guid WorkoutSetId,
        string ExerciseDisplayName,
        int CurrentReps,
        decimal? CurrentLoadKg,
        DateTimeOffset ExpiresAtUtc);

    internal enum WorkoutMutationKind
    {
        EditSet = 0,
        FlagPain = 1,
    }

    internal sealed record PendingWorkoutMutationPrompt(
        WorkoutMutationKind Kind,
        string TargetToken8,
        string? PainLocation = null,
        int? PainSeverity = null);

    internal sealed record QuarantinedUploadContext(
        Guid StagingId,
        Guid UserId,
        Guid ActivePatientId,
        long ChatId,
        int MessageThreadId,
        long ExpectedSenderUserId,
        Guid BlobId,
        string BlobSha256Hex,
        long BlobSizeBytes,
        string OriginalFilename,
        string MimeType,
        ExtractedClinicalPdfDocument ExtractedDocument,
        DocumentIdentityCheckResult IdentityCheck,
        DateTimeOffset ExpiresAtUtc);

    internal sealed record UnmappedTopicBindTarget(
        Guid UserId,
        long ChatId,
        int MessageThreadId,
        Guid PatientId,
        DateTimeOffset ExpiresAtUtc);
}
