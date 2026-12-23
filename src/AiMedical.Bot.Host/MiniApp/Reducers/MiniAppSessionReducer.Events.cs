using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Repositories;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

internal sealed partial class MiniAppSessionReducer
{
    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Validates and resolves collect intake form via single-winner SQLCipher CAS.")]
    private async Task<(bool Accepted, bool ResumedIntakeJob)> ApplyFormSubmittedAsync(
        ITelegramBotTransport transport,
        AccountRecord account,
        PatientProfile patient,
        UiSessionRecord session,
        MiniAppWebAppDataEnvelopeDto envelope,
        long chatId,
        int threadId,
        TopicPurpose purpose,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSurfaceSpecDto? spec = JsonSerializer.Deserialize<UiSurfaceSpecDto>(session.SurfaceSpecJson);
        RawIntakeSubmissionDto? rawSub = envelope.Payload.Deserialize<RawIntakeSubmissionDto>();
        if (spec is null || rawSub is null)
        {
            return (false, false);
        }

        DateOnly todayUtc = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        IntakeSubmissionValidationResult validation = IntakeSubmissionValidator.Validate(spec, rawSub, todayUtc);
        if (!validation.IsValid || validation.ValidatedPayload is null)
        {
            return (false, false);
        }

        IntakeResolutionResult cas = await _uiSessionRepository.TryResolveIntakeSessionAtomicallyAsync(
            account.UserId,
            patient.PatientId,
            session.UiSessionId,
            UiSessionStatus.Completed,
            IntakeSubmissionSourceChannel.MiniAppForm,
            validation.ValidatedPayload,
            nowUtc,
            ct,
            requiredSessionNonce: envelope.SessionNonce,
            requiredChatId: chatId,
            requiredPurpose: purpose).ConfigureAwait(false);

        if (cas.Outcome != IntakeCasOutcome.Won)
        {
            return (false, false);
        }

        _ = await transport.SendTextMessageAsync(
            chatId,
            threadId,
            LocalizeIntakeSavedAck(locale),
            webAppReplyButton: null,
            removeReplyKeyboard: true,
            protectContent: true,
            ct: ct).ConfigureAwait(false);

        return (true, session.ParentJobId.HasValue);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Validates hard-DOB quarantine and revision before committing HITL table edits.")]
    private async Task<(bool Accepted, bool ResumedIntakeJob)> ApplyTableConfirmedAsync(
        ITelegramBotTransport transport,
        AccountRecord account,
        PatientProfile patient,
        UiSessionRecord session,
        MiniAppWebAppDataEnvelopeDto envelope,
        long chatId,
        int threadId,
        TopicPurpose purpose,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (session.PrimaryKind != UiPrimaryKind.EditableTable
            || session.BoundExtractionId is not Guid extractionId)
        {
            return (false, false);
        }

        TableConfirmEventDeltaDto? confirm = envelope.Payload.Deserialize<TableConfirmEventDeltaDto>();
        if (confirm is null)
        {
            return (false, false);
        }

        SqlitePatientClinicalScope clinicalScope = CreateClinicalScope(account, patient, chatId, threadId);
        SqliteExtractionStagingRepository stagingRepo = new(_connectionFactory, _timeProvider);
        StandardizationEngine engine = new(TerminologyBundle.Default);

        (bool accepted, _, int committedCount) = await stagingRepo.ConfirmEditedTableRowsAsync(
            account.UserId,
            account.VaultKdfSalt,
            clinicalScope,
            patient.PatientId,
            extractionId,
            confirm.ExpectedRevision,
            ScrubTableRows(confirm.Rows, patient),
            engine,
            DateOnly.FromDateTime(nowUtc.UtcDateTime),
            ct).ConfigureAwait(false);

        if (!accepted)
        {
            return (false, false);
        }

        _ = await _uiSessionRepository.TryVerifyAndTransitionWebAppSessionAsync(
            account.UserId, patient.PatientId, session.UiSessionId, envelope.SessionNonce, chatId, purpose,
            UiSessionStatus.Completed, JsonSerializer.Serialize(new { committedCount }), nowUtc, ct)
            .ConfigureAwait(false);

        long allowlistRev = await _controlPlane.GetAllowlistRevisionAsync(ct).ConfigureAwait(false);
        _ = await _jobRepository.EnqueueCoalescedStewardRebuildAsync(
            account.UserId, patient.PatientId, chatId, allowlistRev, nowUtc, ct).ConfigureAwait(false);

        string ack = FormatTableConfirmedAck(locale, committedCount, patient.DisplayName);
        _ = await transport.SendTextMessageAsync(
            chatId, threadId, ack, webAppReplyButton: null, removeReplyKeyboard: true, protectContent: true, ct: ct)
            .ConfigureAwait(false);
        return (true, false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Discards HITL staged extraction draft and clears reply keyboard.")]
    private async Task<(bool Accepted, bool ResumedIntakeJob)> ApplyTableDiscardedAsync(
        ITelegramBotTransport transport,
        AccountRecord account,
        PatientProfile patient,
        UiSessionRecord session,
        MiniAppWebAppDataEnvelopeDto envelope,
        long chatId,
        int threadId,
        TopicPurpose purpose,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (session.BoundExtractionId is not Guid extractionId)
        {
            return (false, false);
        }

        (WebAppSessionClaimOutcome claim, _) = await _uiSessionRepository.TryVerifyAndTransitionWebAppSessionAsync(
            account.UserId, patient.PatientId, session.UiSessionId, envelope.SessionNonce, chatId, purpose,
            UiSessionStatus.Cancelled, "{\"discarded\":true}", nowUtc, ct)
            .ConfigureAwait(false);
        if (claim != WebAppSessionClaimOutcome.Accepted)
        {
            return (false, false);
        }

        SqliteExtractionStagingRepository stagingRepo = new(_connectionFactory, _timeProvider);
        await stagingRepo.DiscardDraftAsync(account.UserId, account.VaultKdfSalt, patient.PatientId, extractionId, ct).ConfigureAwait(false);

        string msg = FormatTableDiscardedAck(locale);
        _ = await transport.SendTextMessageAsync(
            chatId, threadId, msg, webAppReplyButton: null, removeReplyKeyboard: true, protectContent: true, ct: ct)
            .ConfigureAwait(false);
        return (true, false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Persists completed checklist items and clears reply keyboard.")]
    private async Task<(bool Accepted, bool ResumedIntakeJob)> ApplyChecklistCompletedAsync(
        ITelegramBotTransport transport,
        AccountRecord account,
        PatientProfile patient,
        UiSessionRecord session,
        MiniAppWebAppDataEnvelopeDto envelope,
        long chatId,
        int threadId,
        TopicPurpose purpose,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ChecklistToggleDeltaDto? checklist = envelope.Payload.Deserialize<ChecklistToggleDeltaDto>();
        if (checklist is null)
        {
            return (false, false);
        }

        string stateJson = JsonSerializer.Serialize(new { completedItemIds = checklist.CompletedItemIds ?? [] });
        (WebAppSessionClaimOutcome claim, _) = await _uiSessionRepository.TryVerifyAndTransitionWebAppSessionAsync(
            account.UserId, patient.PatientId, session.UiSessionId, envelope.SessionNonce, chatId, purpose,
            UiSessionStatus.Completed, stateJson, nowUtc, ct)
            .ConfigureAwait(false);
        if (claim != WebAppSessionClaimOutcome.Accepted)
        {
            return (false, false);
        }

        string ack = FormatChecklistAck(locale, (checklist.CompletedItemIds ?? []).Count);
        _ = await transport.SendTextMessageAsync(
            chatId, threadId, ack, webAppReplyButton: null, removeReplyKeyboard: true, protectContent: true, ct: ct)
            .ConfigureAwait(false);
        return (true, false);
    }

    private SqlitePatientClinicalScope CreateClinicalScope(AccountRecord account, PatientProfile patient, long chatId, int threadId)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(chatId, 0);
        TopicPatientRouteRecord.ValidateThreadAssignment(threadId, TopicPurpose.Clinical, patient.Relationship);
        var exec = new PatientExecutionScope(
            account.UserId, patient.PatientId, patient.Relationship, patient.DateOfBirth, patient.SexAtBirth,
            account.PreferredLanguageTag, patient.IsDemographicsConfirmed);
        return new SqlitePatientClinicalScope(exec, _connectionFactory, _timeProvider);
    }

    private List<EditableTableRowDto> ScrubTableRows(IReadOnlyList<EditableTableRowDto> rows, PatientProfile patient)
    {
        IReadOnlySet<string> names = LlmPromptPiiScrubber.ExtractKnownPatientNames(patient);
        return rows
            .Select(r => r with
            {
                NameText = _piiScrubber.Scrub(r.NameText, names),
                ValueText = _piiScrubber.Scrub(r.ValueText, names),
            })
            .ToList();
    }

    private static string FormatTableConfirmedAck(string locale, int count, string name) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => string.Create(CultureInfo.InvariantCulture, $"Сохранено {count} стандартизированных показателей в карту профиля {name}."),
            LanguageMirroringService.CzechLocale => string.Create(CultureInfo.InvariantCulture, $"Uloženo {count} standardizovaných záznamů do karty pacienta {name}."),
            _ => string.Create(CultureInfo.InvariantCulture, $"Committed {count} standardized observation(s) to {name}'s medical record."),
        };

    private static string FormatTableDiscardedAck(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Черновик таблицы отклонён без изменений медкарты.",
            LanguageMirroringService.CzechLocale => "Návrh tabulky byl zahozen bez úpravy záznamu.",
            _ => "Table draft discarded without modifying the medical record.",
        };

    private static string FormatChecklistAck(string locale, int count) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => string.Create(CultureInfo.InvariantCulture, $"План обновлён: отмечено пунктов — {count}."),
            LanguageMirroringService.CzechLocale => string.Create(CultureInfo.InvariantCulture, $"Plán aktualizován: splněno položek — {count}."),
            _ => string.Create(CultureInfo.InvariantCulture, $"Checklist updated: {count} item(s) marked complete."),
        };
}
