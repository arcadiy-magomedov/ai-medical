using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Harness.Training;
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

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Validates and logs completed Personal Trainer workout sets via ITrainerPatientScope.")]
    private async Task<(bool Accepted, bool ResumedIntakeJob)> ApplyWorkoutBatchAsync(
        ITelegramBotTransport transport,
        AccountRecord account,
        PatientProfile patient,
        UiSessionRecord session,
        MiniAppWebAppDataEnvelopeDto envelope,
        long chatId,
        int threadId,
        TopicPurpose purpose,
        bool finishSession,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (purpose != TopicPurpose.PersonalTrainer || session.PrimaryKind != UiPrimaryKind.WorkoutSessionTracker)
        {
            return (false, false);
        }

        WorkoutBatchSubmissionDeltaDto? batch = envelope.Payload.Deserialize<WorkoutBatchSubmissionDeltaDto>();
        if (batch is null || !TryBuildLoggedWorkoutInputs(batch.Sets, out List<LoggedWorkoutSetInputDto> loggedSets))
        {
            return (false, false);
        }

        UiSessionStatus nextStatus = finishSession ? UiSessionStatus.Completed : UiSessionStatus.Active;
        string nextStateJson = JsonSerializer.Serialize(new { sets = batch.Sets });
        (WebAppSessionClaimOutcome claim, _) = await _uiSessionRepository.TryVerifyAndTransitionWebAppSessionAsync(
            account.UserId, patient.PatientId, session.UiSessionId, envelope.SessionNonce, chatId, purpose, nextStatus, nextStateJson, nowUtc, ct)
            .ConfigureAwait(false);
        if (claim != WebAppSessionClaimOutcome.Accepted)
        {
            return (false, false);
        }

        decimal totalTonnage = 0m;
        if (loggedSets.Count > 0)
        {
            SqliteTrainerPatientScope trainerScope = CreateTrainerScope(account, patient, chatId, threadId);
            var logReq = new LogWorkoutSessionRequestDto(
                PerformedAtUtc: nowUtc,
                RawUserFeedback: $"mini_app_workout:{session.UiSessionId:D}",
                Sets: loggedSets,
                RoutineId: session.BoundRoutineId,
                DurationMinutes: batch.DurationMinutes is int dm ? Math.Clamp(dm, 1, 720) : null,
                SessionRpe: batch.SessionRpe is int srpe ? Math.Clamp(srpe, 1, 10) : null);
            _ = await trainerScope.LogWorkoutSessionAsync(logReq, ct).ConfigureAwait(false);
            totalTonnage = loggedSets.Sum(static s => (s.LoadKg ?? 0m) * s.Reps);
        }

        string ackText = FormatWorkoutBatchAck(locale, loggedSets.Count, totalTonnage, finishSession);
        _ = await transport.SendTextMessageAsync(
            chatId, threadId, ackText, webAppReplyButton: null, removeReplyKeyboard: finishSession, protectContent: true, ct: ct)
            .ConfigureAwait(false);
        return (true, false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Processes workout pain/red-flag hold strictly within Personal Trainer compartment.")]
    private async Task<(bool Accepted, bool ResumedIntakeJob)> ApplyWorkoutPainFlaggedAsync(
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
        if (purpose != TopicPurpose.PersonalTrainer || session.PrimaryKind != UiPrimaryKind.WorkoutSessionTracker)
        {
            return (false, false);
        }

        WorkoutPainFlagDeltaDto? pain = envelope.Payload.Deserialize<WorkoutPainFlagDeltaDto>();
        if (pain is null || string.IsNullOrWhiteSpace(pain.ExerciseCode) || pain.PainSeverity0To10 is < 0 or > 10)
        {
            return (false, false);
        }

        bool hasWarning = pain.WarningSymptoms is { Count: > 0 }
            || ExertionalRedFlagDetector.Detect(pain.LocationNote ?? string.Empty).IsTriggered;
        bool triggerHold = pain.PainSeverity0To10 >= 4 || hasWarning;
        UiSessionStatus nextStatus = triggerHold ? UiSessionStatus.SafetyHeld : UiSessionStatus.Active;
        string stateJson = JsonSerializer.Serialize(new { safetyHoldTriggered = triggerHold, pain.PainSeverity0To10, pain.ExerciseCode });

        (WebAppSessionClaimOutcome claim, _) = await _uiSessionRepository.TryVerifyAndTransitionWebAppSessionAsync(
            account.UserId, patient.PatientId, session.UiSessionId, envelope.SessionNonce, chatId, purpose, nextStatus, stateJson, nowUtc, ct)
            .ConfigureAwait(false);
        if (claim != WebAppSessionClaimOutcome.Accepted)
        {
            return (false, false);
        }

        IReadOnlySet<string> names = LlmPromptPiiScrubber.ExtractKnownPatientNames(patient);
        string? scrubbedLoc = string.IsNullOrWhiteSpace(pain.LocationNote) ? null : _piiScrubber.Scrub(pain.LocationNote, names);
        var painSet = new LoggedWorkoutSetInputDto(
            SetOrder: Math.Max(1, pain.SetOrder),
            ExerciseCode: pain.ExerciseCode.Trim(),
            ExerciseDisplayName: pain.ExerciseCode.Trim(),
            MovementPattern: MovementPattern.Core,
            IsUnilateral: false,
            Reps: 0,
            LoadKg: null,
            DurationSeconds: 1,
            DistanceMeters: null,
            Rir: null,
            Rpe: null,
            PainFlag: true,
            PainLocation: scrubbedLoc,
            PainSeverity: Math.Clamp(Math.Max(1, pain.PainSeverity0To10), 1, 10),
            PainNotes: null);

        SqliteTrainerPatientScope trainerScope = CreateTrainerScope(account, patient, chatId, threadId);
        _ = await trainerScope.LogWorkoutSessionAsync(
            new LogWorkoutSessionRequestDto(nowUtc, $"mini_app_pain:{pain.ExerciseCode}", [painSet], session.BoundRoutineId), ct)
            .ConfigureAwait(false);

        string notice = triggerHold
            ? SafetyDisclaimers.GetExertionalStopBanner(locale)
            : FormatWorkoutBatchAck(locale, 0, 0m, finishSession: false);
        _ = await transport.SendTextMessageAsync(
            chatId, threadId, notice, webAppReplyButton: null, removeReplyKeyboard: triggerHold, protectContent: true, ct: ct)
            .ConfigureAwait(false);
        return (true, false);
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
        if (purpose == TopicPurpose.PersonalTrainer
            || session.PrimaryKind != UiPrimaryKind.EditableTable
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
        if (purpose == TopicPurpose.PersonalTrainer || session.BoundExtractionId is not Guid extractionId)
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

    private static bool TryBuildLoggedWorkoutInputs(
        IReadOnlyList<WorkoutSetEventDeltaDto>? rawSets,
        out List<LoggedWorkoutSetInputDto> logged)
    {
        logged = [];
        if (rawSets is null || rawSets.Count > 64)
        {
            return false;
        }

        int order = 1;
        foreach (WorkoutSetEventDeltaDto item in rawSets)
        {
            if (string.IsNullOrWhiteSpace(item.ExerciseCode) || item.SetOrder < 1 || item.ActualReps is < 0 or > 1000)
            {
                return false;
            }

            decimal? loadKg = ParseOptionalDecimal(item.ActualLoadKgText, 0m, 1000m, out bool loadOk);
            decimal? rpe = ParseOptionalDecimal(item.ActualRpeText, 1m, 10m, out bool rpeOk);
            if (!loadOk || !rpeOk)
            {
                return false;
            }

            if (!item.Completed || item.ActualReps <= 0)
            {
                continue;
            }

            logged.Add(new LoggedWorkoutSetInputDto(
                SetOrder: order++,
                ExerciseCode: item.ExerciseCode.Trim(),
                ExerciseDisplayName: item.ExerciseCode.Trim(),
                MovementPattern: MovementPattern.Core,
                IsUnilateral: false,
                Reps: item.ActualReps,
                LoadKg: loadKg,
                DurationSeconds: null,
                DistanceMeters: null,
                Rir: null,
                Rpe: rpe));
        }

        return true;
    }

    private SqliteTrainerPatientScope CreateTrainerScope(AccountRecord account, PatientProfile patient, long chatId, int threadId)
    {
        var execScope = new TrainerExecutionScope(
            account.UserId, patient.PatientId, patient.Relationship, chatId,
            Math.Max(1, threadId), patient.DateOfBirth, patient.SexAtBirth, account.PreferredLanguageTag);
        return new SqliteTrainerPatientScope(execScope, _connectionFactory, _timeProvider);
    }

    private SqlitePatientClinicalScope CreateClinicalScope(AccountRecord account, PatientProfile patient, long chatId, int threadId)
    {
        var exec = new PatientExecutionScope(
            account.UserId, patient.PatientId, patient.Relationship, chatId,
            threadId, patient.DateOfBirth, patient.SexAtBirth,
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

    private static decimal? ParseOptionalDecimal(string? raw, decimal min, decimal max, out bool valid)
    {
        valid = true;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed)
            || parsed < min
            || parsed > max)
        {
            valid = false;
            return null;
        }

        return parsed;
    }

    private static string FormatWorkoutBatchAck(string locale, int setCount, decimal tonnageKg, bool finishSession)
    {
        string tonnageStr = tonnageKg.ToString("F1", CultureInfo.InvariantCulture);
        string statusEn = finishSession ? "Workout completed" : "Workout progress saved";
        string statusRu = finishSession ? "Тренировка завершена" : "Прогресс сохранён";
        string statusCs = finishSession ? "Trénink dokončen" : "Postup uložen";
        return LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => string.Create(CultureInfo.InvariantCulture, $"{statusRu}: записано подходов — {setCount}, тоннаж — {tonnageStr} кг."),
            LanguageMirroringService.CzechLocale => string.Create(CultureInfo.InvariantCulture, $"{statusCs}: uloženo sérií — {setCount}, tonáž — {tonnageStr} kg."),
            _ => string.Create(CultureInfo.InvariantCulture, $"{statusEn}: {setCount} set(s) logged, session tonnage {tonnageStr} kg."),
        };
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
