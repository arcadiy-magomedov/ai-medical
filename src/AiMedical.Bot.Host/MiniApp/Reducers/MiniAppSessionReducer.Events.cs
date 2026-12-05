using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiMedical.Bot.Host.MiniApp.Projectors;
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
    private async Task HandleInteractionEventAsync(RelayInboundItemDto item, CancellationToken ct)
    {
        if (item.EventFrame is not { Seq: >= 1 } eventFrame)
        {
            return;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        (AccountRecord? account, UiSessionRecord? session) = await ResolveSessionByMailboxAsync(item.MailboxId, ct)
            .ConfigureAwait(false);
        if (account is null || session is null)
        {
            return;
        }

        EventFramePlaintextDto? decrypted = TryDecryptEventFrame(session, eventFrame);
        if (decrypted is null)
        {
            await AuditInvalidEventAndAckAsync(account.UserId, null, session, "aead_event_decrypt_failed", nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        (bool authorized, long tgUserId, string? rejectReason) = await VerifySessionIdentityAndAllowlistAsync(
            account, session, decrypted.RawTelegramInitData, nowUtc, ct).ConfigureAwait(false);
        if (!authorized)
        {
            await AuditInvalidEventAndAckAsync(account.UserId, tgUserId > 0 ? tgUserId : null, session, rejectReason!, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        await DispatchAuthorizedEventByKindAsync(account, session, eventFrame.Seq, decrypted, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private Task DispatchAuthorizedEventByKindAsync(
        AccountRecord account,
        UiSessionRecord session,
        int seq,
        EventFramePlaintextDto decrypted,
        DateTimeOffset nowUtc,
        CancellationToken ct) =>
        decrypted.EventKind switch
        {
            "form_submitted" => ApplyFormSubmittedAsync(account, session, seq, decrypted.Delta, nowUtc, ct),
            "workout_set_updated" => ApplyWorkoutSetUpdatedAsync(account, session, seq, decrypted.Delta, nowUtc, ct),
            "workout_pain_flagged" => ApplyWorkoutPainFlaggedAsync(account, session, seq, decrypted.Delta, nowUtc, ct),
            "table_confirmed" => ApplyTableConfirmedAsync(account, session, seq, decrypted.Delta, nowUtc, ct),
            "table_discarded" => ApplyTableDiscardedAsync(account, session, seq, decrypted.Delta, nowUtc, ct),
            "checklist_toggled" => ApplyChecklistToggledAsync(account, session, seq, decrypted.Delta, nowUtc, ct),
            _ => PublishRejectedAckAsync(session, "unknown_event_kind", ct),
        };

    private async Task ApplyFormSubmittedAsync(
        AccountRecord account,
        UiSessionRecord session,
        int seq,
        JsonElement delta,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        UiSurfaceSpecDto? spec = JsonSerializer.Deserialize<UiSurfaceSpecDto>(session.SurfaceSpecJson);
        RawIntakeSubmissionDto? rawSub = delta.Deserialize<RawIntakeSubmissionDto>();
        if (spec is null || rawSub is null)
        {
            await PublishRejectedAckAsync(session, "invalid_intake_payload", ct).ConfigureAwait(false);
            return;
        }

        DateOnly todayUtc = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        IntakeSubmissionValidationResult validation = IntakeSubmissionValidator.Validate(spec, rawSub, todayUtc);
        if (!validation.IsValid || validation.ValidatedPayload is null)
        {
            await PublishRejectedAckAsync(session, "intake_validation_failed", ct).ConfigureAwait(false);
            return;
        }

        string canonicalJson = BuildCanonicalEventPayload("form_submitted", delta);
        string shaHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson)));
        IntakeResolutionResult cas = await _uiSessionRepository.TryResolveIntakeSessionAtomicallyAsync(
            account.UserId,
            session.PatientId,
            session.UiSessionId,
            UiSessionStatus.Completed,
            IntakeSubmissionSourceChannel.MiniAppForm,
            validation.ValidatedPayload,
            seq,
            shaHex,
            nowUtc,
            ct).ConfigureAwait(false);

        int ackSeq = cas.UpdatedSession?.LastProcessedSeq ?? session.LastProcessedSeq;
        string statusWire = ToStatusWire(cas.UpdatedSession?.Status ?? session.Status);
        await _relayClient.PublishAckAsync(
            session.MailboxId,
            new RelayMailboxAckRequestDto(ackSeq, statusWire, "ok", ackSeq + 1),
            ct).ConfigureAwait(false);
    }

    private async Task ApplyWorkoutSetUpdatedAsync(
        AccountRecord account,
        UiSessionRecord session,
        int seq,
        JsonElement delta,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (session.TopicPurpose != TopicPurpose.PersonalTrainer || session.PrimaryKind != UiPrimaryKind.WorkoutSessionTracker)
        {
            await PublishRejectedAckAsync(session, "compartment_violation", ct).ConfigureAwait(false);
            return;
        }

        WorkoutSetEventDeltaDto? setDelta = delta.Deserialize<WorkoutSetEventDeltaDto>();
        if (setDelta is null || string.IsNullOrWhiteSpace(setDelta.ExerciseCode) || setDelta.SetOrder < 1 || setDelta.ActualReps is < 0 or > 1000)
        {
            await PublishRejectedAckAsync(session, "invalid_workout_set_delta", ct).ConfigureAwait(false);
            return;
        }

        decimal? loadKg = ParseOptionalDecimal(setDelta.ActualLoadKgText, 0m, 1000m, out bool loadOk);
        decimal? rpe = ParseOptionalDecimal(setDelta.ActualRpeText, 1m, 10m, out bool rpeOk);
        if (!loadOk || !rpeOk)
        {
            await PublishRejectedAckAsync(session, "workout_decimal_out_of_bounds", ct).ConfigureAwait(false);
            return;
        }

        string canonicalJson = BuildCanonicalEventPayload("workout_set_updated", delta);
        UiEventApplyResult apply = await _uiSessionRepository.TryApplyContiguousEventAsync(
            account.UserId,
            session.PatientId,
            session.UiSessionId,
            seq,
            "workout_set_updated",
            canonicalJson,
            cur => ProjectWorkoutSetState(cur, setDelta),
            nowUtc,
            ct).ConfigureAwait(false);

        if (apply.Outcome == UiEventSeqOutcome.Applied && setDelta.Completed && apply.SessionStatus != UiSessionStatus.SafetyHeld)
        {
            await PersistLoggedWorkoutSetViaTrainerScopeAsync(account, session, setDelta, loadKg, rpe, painFlag: false, null, null, nowUtc, ct)
                .ConfigureAwait(false);
        }

        await PublishApplyResultAckAsync(account, session, apply, ct).ConfigureAwait(false);
    }

    private async Task ApplyWorkoutPainFlaggedAsync(
        AccountRecord account,
        UiSessionRecord session,
        int seq,
        JsonElement delta,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (session.TopicPurpose != TopicPurpose.PersonalTrainer || session.PrimaryKind != UiPrimaryKind.WorkoutSessionTracker)
        {
            await PublishRejectedAckAsync(session, "compartment_violation", ct).ConfigureAwait(false);
            return;
        }

        WorkoutPainFlagDeltaDto? painDelta = delta.Deserialize<WorkoutPainFlagDeltaDto>();
        if (painDelta is null || painDelta.PainSeverity0To10 is < 0 or > 10)
        {
            await PublishRejectedAckAsync(session, "invalid_pain_delta", ct).ConfigureAwait(false);
            return;
        }

        bool hasWarningSymptom = painDelta.WarningSymptoms is { Count: > 0 }
            || ExertionalRedFlagDetector.Detect(painDelta.LocationNote ?? string.Empty).IsTriggered;
        bool triggerSafetyHold = painDelta.PainSeverity0To10 >= 4 || hasWarningSymptom;

        string canonicalJson = BuildCanonicalEventPayload("workout_pain_flagged", delta);
        UiEventApplyResult apply = await _uiSessionRepository.TryApplyContiguousEventAsync(
            account.UserId,
            session.PatientId,
            session.UiSessionId,
            seq,
            "workout_pain_flagged",
            canonicalJson,
            cur => ProjectPainFlagState(cur, painDelta, triggerSafetyHold),
            nowUtc,
            ct).ConfigureAwait(false);

        if (apply.Outcome == UiEventSeqOutcome.Applied)
        {
            var stubSet = new WorkoutSetEventDeltaDto(painDelta.ExerciseCode, Math.Max(1, painDelta.SetOrder), false, 0);
            await PersistLoggedWorkoutSetViaTrainerScopeAsync(
                account, session, stubSet, null, null, painFlag: true, painDelta.PainSeverity0To10, painDelta.LocationNote, nowUtc, ct)
                .ConfigureAwait(false);

            if (triggerSafetyHold)
            {
                string stopBanner = SafetyDisclaimers.GetExertionalStopBanner(account.PreferredLanguageTag);
                _ = await _coordinatorTransport.SendTextMessageAsync(
                    session.TelegramChatId, session.MessageThreadId, stopBanner, protectContent: true, ct: ct).ConfigureAwait(false);
            }
        }

        await PublishApplyResultAckAsync(account, session, apply, ct).ConfigureAwait(false);
    }

    private async Task ApplyTableConfirmedAsync(
        AccountRecord account,
        UiSessionRecord session,
        int seq,
        JsonElement delta,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (session.TopicPurpose == TopicPurpose.PersonalTrainer
            || session.PrimaryKind != UiPrimaryKind.EditableTable
            || session.BoundExtractionId is not Guid extractionId)
        {
            await PublishRejectedAckAsync(session, "compartment_or_binding_violation", ct).ConfigureAwait(false);
            return;
        }

        TableConfirmEventDeltaDto? confirmDelta = delta.Deserialize<TableConfirmEventDeltaDto>();
        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, session.PatientId, ct).ConfigureAwait(false);
        if (confirmDelta is null || patient is null)
        {
            await PublishRejectedAckAsync(session, "invalid_table_confirm", ct).ConfigureAwait(false);
            return;
        }

        SqlitePatientClinicalScope clinicalScope = CreateClinicalScope(account, patient, session);
        SqliteExtractionStagingRepository stagingRepo = new(_connectionFactory, _timeProvider);
        StandardizationEngine engine = new(TerminologyBundle.Default);

        (bool accepted, string? rejectReason, int committedCount) = await stagingRepo.ConfirmEditedTableRowsAsync(
            account.UserId,
            account.VaultKdfSalt,
            clinicalScope,
            patient.PatientId,
            extractionId,
            confirmDelta.ExpectedRevision,
            ScrubTableRows(confirmDelta.Rows, patient),
            engine,
            DateOnly.FromDateTime(nowUtc.UtcDateTime),
            ct).ConfigureAwait(false);

        if (!accepted)
        {
            await PublishRejectedAckAsync(session, rejectReason ?? "table_confirm_rejected", ct).ConfigureAwait(false);
            return;
        }

        string canonicalJson = BuildCanonicalEventPayload("table_confirmed", delta);
        UiEventApplyResult apply = await _uiSessionRepository.TryApplyContiguousEventAsync(
            account.UserId,
            session.PatientId,
            session.UiSessionId,
            seq,
            "table_confirmed",
            canonicalJson,
            cur => (JsonSerializer.Serialize(new { committedCount }), UiSessionStatus.Completed, cur.SurfaceRev + 1),
            nowUtc,
            ct).ConfigureAwait(false);

        long allowlistRev = await _controlPlane.GetAllowlistRevisionAsync(ct).ConfigureAwait(false);
        _ = await _jobRepository.EnqueueCoalescedStewardRebuildAsync(
            account.UserId, patient.PatientId, session.TelegramChatId, allowlistRev, nowUtc, ct).ConfigureAwait(false);

        await PublishApplyResultAckAsync(account, session, apply, ct).ConfigureAwait(false);
    }

    private async Task ApplyTableDiscardedAsync(
        AccountRecord account,
        UiSessionRecord session,
        int seq,
        JsonElement delta,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (session.TopicPurpose == TopicPurpose.PersonalTrainer || session.BoundExtractionId is not Guid extractionId)
        {
            await PublishRejectedAckAsync(session, "compartment_or_binding_violation", ct).ConfigureAwait(false);
            return;
        }

        SqliteExtractionStagingRepository stagingRepo = new(_connectionFactory, _timeProvider);
        await stagingRepo.DiscardDraftAsync(account.UserId, account.VaultKdfSalt, session.PatientId, extractionId, ct).ConfigureAwait(false);

        string canonicalJson = BuildCanonicalEventPayload("table_discarded", delta);
        UiEventApplyResult apply = await _uiSessionRepository.TryApplyContiguousEventAsync(
            account.UserId,
            session.PatientId,
            session.UiSessionId,
            seq,
            "table_discarded",
            canonicalJson,
            static cur => ("{\"discarded\":true}", UiSessionStatus.Cancelled, cur.SurfaceRev + 1),
            nowUtc,
            ct).ConfigureAwait(false);

        await PublishApplyResultAckAsync(account, session, apply, ct).ConfigureAwait(false);
    }

    private async Task ApplyChecklistToggledAsync(
        AccountRecord account,
        UiSessionRecord session,
        int seq,
        JsonElement delta,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ChecklistToggleDeltaDto? toggle = delta.Deserialize<ChecklistToggleDeltaDto>();
        if (toggle is null || string.IsNullOrWhiteSpace(toggle.ItemId))
        {
            await PublishRejectedAckAsync(session, "invalid_checklist_delta", ct).ConfigureAwait(false);
            return;
        }

        string canonicalJson = BuildCanonicalEventPayload("checklist_toggled", delta);
        UiEventApplyResult apply = await _uiSessionRepository.TryApplyContiguousEventAsync(
            account.UserId,
            session.PatientId,
            session.UiSessionId,
            seq,
            "checklist_toggled",
            canonicalJson,
            cur => ProjectChecklistState(cur, toggle),
            nowUtc,
            ct).ConfigureAwait(false);

        await PublishApplyResultAckAsync(account, session, apply, ct).ConfigureAwait(false);
    }

    private async Task PersistLoggedWorkoutSetViaTrainerScopeAsync(
        AccountRecord account,
        UiSessionRecord session,
        WorkoutSetEventDeltaDto setDelta,
        decimal? loadKg,
        decimal? rpe,
        bool painFlag,
        int? painSeverity,
        string? painLocation,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, session.PatientId, ct).ConfigureAwait(false);
        if (patient is null)
        {
            return;
        }

        var execScope = new TrainerExecutionScope(
            account.UserId, patient.PatientId, patient.Relationship, session.TelegramChatId,
            Math.Max(1, session.MessageThreadId), patient.DateOfBirth, patient.SexAtBirth, account.PreferredLanguageTag);
        SqliteTrainerPatientScope trainerScope = new(execScope, _connectionFactory, _timeProvider);

        IReadOnlySet<string> names = LlmPromptPiiScrubber.ExtractKnownPatientNames(patient);
        string? scrubbedPainLoc = string.IsNullOrWhiteSpace(painLocation) ? null : _piiScrubber.Scrub(painLocation, names);
        int safeReps = Math.Max(0, setDelta.ActualReps);
        var setInput = new LoggedWorkoutSetInputDto(
            SetOrder: setDelta.SetOrder,
            ExerciseCode: setDelta.ExerciseCode,
            ExerciseDisplayName: setDelta.ExerciseCode,
            MovementPattern: MovementPattern.Core,
            IsUnilateral: false,
            Reps: safeReps,
            LoadKg: loadKg,
            DurationSeconds: safeReps == 0 ? 1 : null,
            DistanceMeters: null,
            Rir: null,
            Rpe: rpe,
            PainFlag: painFlag,
            PainLocation: scrubbedPainLoc,
            PainSeverity: painFlag ? Math.Clamp(painSeverity ?? 4, 1, 10) : null,
            PainNotes: null);

        var logReq = new LogWorkoutSessionRequestDto(
            PerformedAtUtc: nowUtc,
            RawUserFeedback: $"mini_app:{setDelta.ExerciseCode}#{setDelta.SetOrder}",
            Sets: [setInput],
            RoutineId: session.BoundRoutineId);
        _ = await trainerScope.LogWorkoutSessionAsync(logReq, ct).ConfigureAwait(false);
    }

    private SqlitePatientClinicalScope CreateClinicalScope(
        AccountRecord account,
        PatientProfile patient,
        UiSessionRecord session)
    {
        var exec = new PatientExecutionScope(
            account.UserId, patient.PatientId, patient.Relationship, session.TelegramChatId,
            session.MessageThreadId, patient.DateOfBirth, patient.SexAtBirth,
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

    private async Task PublishApplyResultAckAsync(
        AccountRecord account,
        UiSessionRecord session,
        UiEventApplyResult apply,
        CancellationToken ct)
    {
        string outcome = apply.Outcome switch
        {
            UiEventSeqOutcome.Applied or UiEventSeqOutcome.DuplicateRetry => "ok",
            UiEventSeqOutcome.GapDetected => "gap_detected",
            UiEventSeqOutcome.ConflictNeedsResync => "conflict_needs_resync",
            _ => "rejected",
        };

        SurfaceFrameDto? resyncFrame = null;
        if (apply.Outcome == UiEventSeqOutcome.ConflictNeedsResync)
        {
            resyncFrame = await TryBuildResyncSurfaceFrameAsync(account, session, apply, ct).ConfigureAwait(false);
        }

        await _relayClient.PublishAckAsync(
            session.MailboxId,
            new RelayMailboxAckRequestDto(
                DurableAckSeq: apply.DurableAckSeq,
                Status: ToStatusWire(apply.SessionStatus),
                Outcome: outcome,
                ExpectedSeq: apply.ExpectedSeq,
                ResyncSurfaceFrame: resyncFrame),
            ct).ConfigureAwait(false);
    }

    private async Task<SurfaceFrameDto?> TryBuildResyncSurfaceFrameAsync(
        AccountRecord account,
        UiSessionRecord session,
        UiEventApplyResult apply,
        CancellationToken ct)
    {
        if (!_latestLaunchNonceByMailbox.TryGetValue(session.MailboxId, out string? launchNonce))
        {
            return null;
        }

        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, session.PatientId, ct).ConfigureAwait(false);
        UiSurfaceSpecDto? spec = JsonSerializer.Deserialize<UiSurfaceSpecDto>(session.SurfaceSpecJson);
        if (patient is null || spec is null)
        {
            return null;
        }

        PatientHeaderBadgeDto badge = PatientHeaderBadgeFactory.Create(
            patient, patient.GetCurrentAge(_timeProvider), session.TopicPurpose, account.PreferredLanguageTag);
        var env = new UiSurfaceEnvelopeDto(
            session.UiSessionId, badge, spec, apply.CurrentStateJson, apply.DurableAckSeq, apply.SessionStatus);
        return E2eeMiniAppCryptoCodec.EncryptSurfaceFrame(
            session.MailboxId, session.BootKeyB64, launchNonce, session.SurfaceRev + 1, env);
    }

    private static (string NextStateJson, UiSessionStatus NextStatus, int NextSurfaceRev) ProjectWorkoutSetState(
        UiSessionRecord current,
        WorkoutSetEventDeltaDto delta)
    {
        if (current.Status == UiSessionStatus.SafetyHeld)
        {
            return (current.CurrentStateJson, UiSessionStatus.SafetyHeld, current.SurfaceRev);
        }

        JsonObject root = ParseJsonObjectOrEmpty(current.CurrentStateJson);
        JsonObject setsObj = root["sets"] as JsonObject ?? new JsonObject();
        string key = string.Create(CultureInfo.InvariantCulture, $"{delta.ExerciseCode}:{delta.SetOrder}");
        setsObj[key] = JsonSerializer.SerializeToNode(delta);
        root["sets"] = setsObj;
        return (root.ToJsonString(), current.Status, current.SurfaceRev + 1);
    }

    private static (string NextStateJson, UiSessionStatus NextStatus, int NextSurfaceRev) ProjectPainFlagState(
        UiSessionRecord current,
        WorkoutPainFlagDeltaDto delta,
        bool safetyHold)
    {
        JsonObject root = ParseJsonObjectOrEmpty(current.CurrentStateJson);
        root["safetyHoldTriggered"] = safetyHold;
        root["latestPainSeverity"] = delta.PainSeverity0To10;
        root["latestPainExercise"] = delta.ExerciseCode;
        UiSessionStatus nextStatus = safetyHold ? UiSessionStatus.SafetyHeld : current.Status;
        return (root.ToJsonString(), nextStatus, current.SurfaceRev + 1);
    }

    private static (string NextStateJson, UiSessionStatus NextStatus, int NextSurfaceRev) ProjectChecklistState(
        UiSessionRecord current,
        ChecklistToggleDeltaDto toggle)
    {
        JsonObject root = ParseJsonObjectOrEmpty(current.CurrentStateJson);
        JsonObject items = root["items"] as JsonObject ?? new JsonObject();
        items[toggle.ItemId] = toggle.Completed;
        root["items"] = items;
        return (root.ToJsonString(), current.Status, current.SurfaceRev + 1);
    }

    private static JsonObject ParseJsonObjectOrEmpty(string json) =>
        JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? new JsonObject();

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

    private static EventFramePlaintextDto? TryDecryptEventFrame(UiSessionRecord session, EventFrameDto frame)
    {
        try
        {
            return E2eeMiniAppCryptoCodec.DecryptEventFrame(session.MailboxId, session.BootKeyB64, frame);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    private async Task AuditInvalidEventAndAckAsync(
        Guid userId,
        long? tgUserId,
        UiSessionRecord session,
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
                TelegramUserId: tgUserId,
                TelegramChatId: session.TelegramChatId,
                MessageThreadId: session.MessageThreadId,
                DetailsJson: JsonSerializer.Serialize(new { surface = "mini_app_event", reason })),
            ct).ConfigureAwait(false);
        await PublishRejectedAckAsync(session, reason, ct).ConfigureAwait(false);
    }

    private Task PublishRejectedAckAsync(UiSessionRecord session, string outcomeReason, CancellationToken ct) =>
        _relayClient.PublishAckAsync(
            session.MailboxId,
            new RelayMailboxAckRequestDto(session.LastProcessedSeq, ToStatusWire(session.Status), $"rejected:{outcomeReason}", session.LastProcessedSeq + 1),
            ct);

    private static string BuildCanonicalEventPayload(string eventKind, JsonElement delta) =>
        $"{eventKind}|{delta.GetRawText()}";

    private static string ToStatusWire(UiSessionStatus status) =>
        status switch
        {
            UiSessionStatus.AwaitingSubmission => "awaiting_submission",
            UiSessionStatus.Active => "active",
            UiSessionStatus.SafetyHeld => "safety_held",
            UiSessionStatus.Completed => "completed",
            UiSessionStatus.SupersededByChat => "superseded_by_chat",
            UiSessionStatus.Cancelled => "cancelled",
            UiSessionStatus.Expired => "expired",
            _ => "revoked",
        };
}
