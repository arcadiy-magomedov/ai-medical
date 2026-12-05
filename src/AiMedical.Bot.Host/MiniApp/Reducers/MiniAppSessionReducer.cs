using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Verifies inbound <c>Message.WebAppData</c> submissions (<c>&lt;= 4,096</c> bytes) against per-session CSPRNG <c>session_nonce</c>,
/// active <c>patient_id</c>, <c>telegram_chat_id</c>, and <see cref="TopicPurpose"/> compartment, then executes atomic
/// SQLCipher reducers and sends confirmation with <c>ReplyKeyboardRemove</c> (<c>SPEC-13</c>).
/// </summary>
internal sealed partial class MiniAppSessionReducer
{
    private readonly IControlPlaneRepository _controlPlane;
    private readonly SqliteUiSessionRepository _uiSessionRepository;
    private readonly IBackgroundJobRepository _jobRepository;
    private readonly SqlCipherConnectionFactory _connectionFactory;
    private readonly LlmPromptPiiScrubber _piiScrubber;
    private readonly TimeProvider _timeProvider;

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Composition-root reducer binding SQLCipher vaults, control-plane, PII scrubber, and clock.")]
    public MiniAppSessionReducer(
        IControlPlaneRepository controlPlane,
        SqliteUiSessionRepository uiSessionRepository,
        IBackgroundJobRepository jobRepository,
        SqlCipherConnectionFactory connectionFactory,
        LlmPromptPiiScrubber piiScrubber,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(controlPlane);
        ArgumentNullException.ThrowIfNull(uiSessionRepository);
        ArgumentNullException.ThrowIfNull(jobRepository);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(piiScrubber);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _controlPlane = controlPlane;
        _uiSessionRepository = uiSessionRepository;
        _jobRepository = jobRepository;
        _connectionFactory = connectionFactory;
        _piiScrubber = piiScrubber;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Validates and reduces an inbound <c>Message.WebAppData.Data</c> submission within an already authenticated private chat and active route.
    /// </summary>
    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Verifies bound account, patient, chat, thread, compartment, and active transport.")]
    public async Task<(bool Accepted, bool ResumedIntakeJob)> ProcessWebAppDataAsync(
        ITelegramBotTransport transport,
        AccountRecord account,
        PatientProfile activePatient,
        long senderUserId,
        long chatId,
        int messageThreadId,
        TopicPurpose activePurpose,
        string locale,
        string? rawWebAppDataJson,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(activePatient);

        if (!MiniAppFragmentCodec.TryParseWebAppDataJson(rawWebAppDataJson, out MiniAppWebAppDataEnvelopeDto? envelope, out string? parseError)
            || envelope is null)
        {
            await AppendRejectedWebAppAuditAsync(account.UserId, senderUserId, chatId, messageThreadId, parseError ?? "invalid_envelope", nowUtc, ct)
                .ConfigureAwait(false);
            return (false, false);
        }

        (WebAppSessionClaimOutcome precheck, UiSessionRecord? session) = await _uiSessionRepository
            .VerifyWebAppSessionAsync(account.UserId, activePatient.PatientId, envelope.UiSessionId, envelope.SessionNonce, chatId, activePurpose, nowUtc, ct)
            .ConfigureAwait(false);

        if (precheck != WebAppSessionClaimOutcome.Accepted || session is null)
        {
            await AppendRejectedWebAppAuditAsync(account.UserId, senderUserId, chatId, messageThreadId, $"guard_{precheck}", nowUtc, ct)
                .ConfigureAwait(false);
            return (false, false);
        }

        return await DispatchVerifiedWebAppKindAsync(
            transport, account, activePatient, session, envelope, senderUserId, chatId, messageThreadId, activePurpose, locale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Routes verified WebAppData envelope to compartment-isolated reducer.")]
    private Task<(bool Accepted, bool ResumedIntakeJob)> DispatchVerifiedWebAppKindAsync(
        ITelegramBotTransport transport,
        AccountRecord account,
        PatientProfile patient,
        UiSessionRecord session,
        MiniAppWebAppDataEnvelopeDto envelope,
        long senderUserId,
        long chatId,
        int threadId,
        TopicPurpose purpose,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct) =>
        envelope.Kind switch
        {
            "form_submitted" => ApplyFormSubmittedAsync(transport, account, patient, session, envelope, chatId, threadId, purpose, locale, nowUtc, ct),
            "workout_session_completed" => ApplyWorkoutBatchAsync(transport, account, patient, session, envelope, chatId, threadId, purpose, finishSession: true, locale, nowUtc, ct),
            "workout_progress_saved" => ApplyWorkoutBatchAsync(transport, account, patient, session, envelope, chatId, threadId, purpose, finishSession: false, locale, nowUtc, ct),
            "workout_pain_flagged" => ApplyWorkoutPainFlaggedAsync(transport, account, patient, session, envelope, chatId, threadId, purpose, locale, nowUtc, ct),
            "editable_table_confirmed" => ApplyTableConfirmedAsync(transport, account, patient, session, envelope, chatId, threadId, purpose, locale, nowUtc, ct),
            "editable_table_discarded" => ApplyTableDiscardedAsync(transport, account, patient, session, envelope, chatId, threadId, purpose, locale, nowUtc, ct),
            "checklist_completed" => ApplyChecklistCompletedAsync(transport, account, patient, session, envelope, chatId, threadId, purpose, locale, nowUtc, ct),
            _ => RejectUnknownKindAsync(account.UserId, senderUserId, chatId, threadId, envelope.Kind, nowUtc, ct),
        };

    private async Task<(bool Accepted, bool ResumedIntakeJob)> RejectUnknownKindAsync(
        Guid userId,
        long senderUserId,
        long chatId,
        int threadId,
        string kind,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await AppendRejectedWebAppAuditAsync(userId, senderUserId, chatId, threadId, $"unknown_kind:{kind}", nowUtc, ct)
            .ConfigureAwait(false);
        return (false, false);
    }

    private async Task AppendRejectedWebAppAuditAsync(
        Guid userId,
        long senderUserId,
        long chatId,
        int threadId,
        string reason,
        DateTimeOffset nowUtc,
        CancellationToken ct) =>
        _ = await _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.UnauthorizedUpdateDropped,
                Outcome: SecurityAuditOutcome.Denied,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: userId,
                TelegramUserId: senderUserId,
                TelegramChatId: chatId,
                MessageThreadId: threadId,
                DetailsJson: JsonSerializer.Serialize(new { surface = "mini_app_web_app_data", reason })),
            ct).ConfigureAwait(false);

    private static string LocalizeIntakeSavedAck(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Ответы анкеты получены — формирую медицинский разбор...",
            LanguageMirroringService.CzechLocale => "Odpovědi z dotazníku přijaty — připravuji klinické vyhodnocení...",
            _ => "Intake answers received — preparing your clinical review...",
        };
}
