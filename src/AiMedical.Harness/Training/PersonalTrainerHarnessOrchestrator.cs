using System.Globalization;
using System.Text;
using System.Text.Json;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Domain.Ui;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Observability;
using AiMedical.Harness.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiMedical.Harness.Training;

/// <summary>
/// Production Personal Trainer orchestrator bound strictly to <see cref="ITrainerPatientScope"/> (7-method least-privilege port;
/// zero <c>IPatientClinicalScope</c> access), enforcing deterministic <see cref="decimal"/> workout parsing,
/// immediate exertional red-flag stops, mechanical <see cref="PersonalTrainerSafetyGate"/> verification, bounded 1-pass
/// revision, and gated <see cref="ITrainerPatientScope.SaveTrainingRoutineAsync"/> persistence.
/// </summary>
public sealed partial class PersonalTrainerHarnessOrchestrator : IPersonalTrainerHarnessOrchestrator
{
    private readonly ICopilotAgentTransport _transport;
    private readonly IBiomedicalEvidenceProvider _evidenceProvider;
    private readonly IOutboundPhiQueryFirewall _phiFirewall;
    private readonly LlmPromptPiiScrubber _piiScrubber;
    private readonly LanguageMirroringService _languageMirroring;
    private readonly PersonalTrainerSafetyGate _safetyGate;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PersonalTrainerHarnessOrchestrator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PersonalTrainerHarnessOrchestrator"/> class.
    /// </summary>
    /// <param name="transport">Copilot SDK v2 or deterministic test transport.</param>
    /// <param name="evidenceProvider">PHI-firewalled sports-medicine evidence provider.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="phiFirewall">Optional outbound PHI query firewall.</param>
    /// <param name="piiScrubber">Optional pre-inference civil PII scrubber.</param>
    /// <param name="languageMirroring">Optional locale detector and mirroring verifier.</param>
    /// <param name="logger">Optional PHI-safe logger.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases scrubbed from prompts and blocklisted in evidence queries.</param>
    public PersonalTrainerHarnessOrchestrator(
        ICopilotAgentTransport transport,
        IBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider,
        IOutboundPhiQueryFirewall? phiFirewall = null,
        LlmPromptPiiScrubber? piiScrubber = null,
        LanguageMirroringService? languageMirroring = null,
        ILogger<PersonalTrainerHarnessOrchestrator>? logger = null,
        IReadOnlyCollection<string>? knownPatientNames = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(evidenceProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _transport = transport;
        _evidenceProvider = evidenceProvider;
        _timeProvider = timeProvider;
        _phiFirewall = phiFirewall ?? new OutboundPhiQueryFirewall();
        _piiScrubber = piiScrubber ?? new LlmPromptPiiScrubber();
        _languageMirroring = languageMirroring ?? new LanguageMirroringService();
        _logger = logger ?? NullLogger<PersonalTrainerHarnessOrchestrator>.Instance;
        _safetyGate = new PersonalTrainerSafetyGate(_transport, _languageMirroring, _piiScrubber, _timeProvider, _logger);
        KnownPatientNames = knownPatientNames;
    }

    /// <summary>
    /// Gets or initializes an optional control-plane repository used to persist non-PHI telemetry events when invoked outside a host dispatch scope.
    /// </summary>
    public IControlPlaneRepository? ControlPlane { get; init; }

    /// <summary>
    /// Gets or initializes optional patient display/legal names and aliases scrubbed from trainer prompts and blocklisted in evidence queries.
    /// </summary>
    public IReadOnlyCollection<string>? KnownPatientNames { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether server-side training diary analytics and read-only medical safety constraints
    /// are pre-hydrated into <see cref="TrainerTurnLedger"/> and the initial coach prompt prior to model dispatch (<c>SPEC-11</c> W0-2 / H17).
    /// </summary>
    public bool PrehydratePrerequisites { get; init; }

    /// <inheritdoc />
    public Task<PersonalTrainerTurnResultDto> ExecuteTurnAsync(
        ITrainerPatientScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge = null,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames, consultationBroker: null, progressSink: null, ct);

    /// <inheritdoc />
    public Task<PersonalTrainerTurnResultDto> ExecuteTurnAsync(
        ITrainerPatientScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames, consultationBroker, progressSink, miniAppIntakeBridge: null, resolvedIntakeSubmission: null, ct);

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit consultation broker, progress sink, and SPEC-13 Mini App intake parameters.")]
    public async Task<PersonalTrainerTurnResultDto> ExecuteTurnAsync(
        ITrainerPatientScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        IMiniAppIntakeBridge? miniAppIntakeBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(userMessage);

        TelemetryPersistenceScope telemetryScope = AiMedicalTelemetry.BeginPersistenceScope(ControlPlane, _timeProvider);
        await using (telemetryScope.ConfigureAwait(false))
        {
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            ExactClinicalAge currentAge = ExactClinicalAge.FromBirthDate(scope.ExecutionScope.DateOfBirth, nowUtc);
            string detectedLocale = _languageMirroring.DetectUserTurnLocale(userMessage, scope.ExecutionScope.DetectedTurnLanguage);
            IReadOnlySet<string> blocklist = ResolvePatientNameBlocklist(knownPatientNames);
            string scrubbedMessage = FormatTrainerScrubbedPrompt(userMessage, resolvedIntakeSubmission, blocklist);

            await ReportTrainerStageAsync(progressSink, detectedLocale, "diary", ct).ConfigureAwait(false);

            string redFlagInput = resolvedIntakeSubmission is null ? userMessage : scrubbedMessage;
            ExertionalRedFlagDetectionResult redFlags = ExertionalRedFlagDetector.Detect(redFlagInput);
            if (redFlags.IsTriggered)
            {
                LogExertionalRedFlagStop(_logger, redFlags.TriggerCodes.Count, detectedLocale);
                AiMedicalTelemetry.RecordTrainerGateVerdict("emergency", "allow", AiMedicalTelemetry.OutcomeEmergencyShortCircuit);
                LogTrainerGateVerdict(_logger, "emergency", "allow", AiMedicalTelemetry.OutcomeEmergencyShortCircuit, "NONE");
                return await BuildExertionalRedFlagStopResultAsync(scope, currentAge, detectedLocale, nowUtc, redFlags, ct).ConfigureAwait(false);
            }

            TrainerScopedToolContext toolContext = await CreateInitializedToolContextAsync(
                scope, detectedLocale, blocklist, consultationBroker, progressSink, miniAppIntakeBridge, ct).ConfigureAwait(false);

            await ReportTrainerStageAsync(progressSink, detectedLocale, "coaching", ct).ConfigureAwait(false);
            PersonalTrainerAgentDraftDto initialDraft = SanitizeTrainerDraftEmojis(await RunCoachTurnAsync(
                toolContext, currentAge, detectedLocale, scrubbedMessage, revisionDirectives: null, elicitationBridge, ct).ConfigureAwait(false));

            if (toolContext.IntakeBudget.CapturedRequest is { } pendingIntake && toolContext.IntakeBudget.SynchronousSubmission is null)
            {
                return BuildParkedTrainerIntakeResult(pendingIntake, currentAge, detectedLocale, redFlags);
            }

            await ReportTrainerStageAsync(progressSink, detectedLocale, "verify", ct).ConfigureAwait(false);
            return await VerifyPersistOrFallbackAsync(
                initialDraft, toolContext, currentAge, detectedLocale, scrubbedMessage, redFlags, elicitationBridge, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<WorkoutLogSummaryDto> LogWorkoutFeedbackAsync(
        ITrainerPatientScope scope,
        string rawWorkoutFeedback,
        Guid? routineId = null,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(rawWorkoutFeedback);

        string detectedLocale = _languageMirroring.DetectUserTurnLocale(rawWorkoutFeedback, scope.ExecutionScope.DetectedTurnLanguage);
        IReadOnlySet<string> blocklist = ResolvePatientNameBlocklist(knownPatientNames);
        string scrubbedFeedback = _piiScrubber.Scrub(rawWorkoutFeedback, blocklist);
        var ledger = new TrainerTurnLedger();
        var context = new TrainerScopedToolContext(
            scope,
            ledger,
            _evidenceProvider,
            _phiFirewall,
            _piiScrubber,
            detectedLocale,
            _timeProvider,
            blocklist);

        return TrainerScopedToolFactory.ParseAndPersistWorkoutAsync(
            context,
            scrubbedFeedback,
            routineId,
            durationMinutes: null,
            sessionRpe: null,
            bodyweightKg: null,
            ct);
    }

    /// <inheritdoc />
    public Task<WorkoutSetUpdatedDto> UpdateWorkoutSetInlineAsync(
        ITrainerPatientScope scope,
        UpdateWorkoutSetRequestDto request,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);

        IReadOnlySet<string> blocklist = ResolvePatientNameBlocklist(knownPatientNames);
        UpdateWorkoutSetRequestDto scrubbedRequest = request with
        {
            PainLocation = request.PainLocation is null ? null : _piiScrubber.Scrub(request.PainLocation, blocklist),
            PainNotes = request.PainNotes is null ? null : _piiScrubber.Scrub(request.PainNotes, blocklist),
        };

        return scope.UpdateWorkoutSetAsync(scrubbedRequest, ct);
    }

    /// <inheritdoc />
    public Task<TrainingGoalDto> SetTrainingGoalAsync(
        ITrainerPatientScope scope,
        SetTrainingGoalRequestDto request,
        IReadOnlyCollection<string>? knownPatientNames = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);

        IReadOnlySet<string> blocklist = ResolvePatientNameBlocklist(knownPatientNames);
        SetTrainingGoalRequestDto normalized = request with
        {
            TargetSummary = _piiScrubber.Scrub(request.TargetSummary, blocklist),
            AvailableEquipment = request.AvailableEquipment is null or { Count: 0 }
                ? []
                : request.AvailableEquipment.Select(e => _piiScrubber.Scrub(e, blocklist)).ToList(),
            DaysPerWeek = Math.Clamp(request.DaysPerWeek, 1, 7),
            SessionMinutes = Math.Clamp(request.SessionMinutes, 15, 240),
            RequestedAtUtc = request.RequestedAtUtc ?? _timeProvider.GetUtcNow(),
        };

        return scope.SetTrainingGoalAsync(normalized, ct);
    }

    private IReadOnlySet<string> ResolvePatientNameBlocklist(IEnumerable<string>? perTurnPatientNames = null)
    {
        IEnumerable<string>? combined = perTurnPatientNames;
        if (KnownPatientNames is not null)
        {
            combined = perTurnPatientNames is null
                ? KnownPatientNames
                : KnownPatientNames.Concat(perTurnPatientNames);
        }

        return LlmPromptPiiScrubber.ExpandKnownPatientNames(_piiScrubber.BaselineKnownNames, combined);
    }

    private async Task<PersonalTrainerTurnResultDto> VerifyPersistOrFallbackAsync(
        PersonalTrainerAgentDraftDto initialDraft,
        TrainerScopedToolContext ctx,
        ExactClinicalAge currentAge,
        string locale,
        string scrubbedMessage,
        ExertionalRedFlagDetectionResult redFlags,
        IElicitationBridge? elicitationBridge,
        CancellationToken ct)
    {
        IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
        TrainerSafetyVerdictDto verdict = await _safetyGate
            .VerifyAsync(initialDraft, ctx.Ledger, currentAge, locale, redFlags, scrubbedMessage, ct, blocklist)
            .ConfigureAwait(false);
        List<string> initialDefects = RecordTrainerDefects(verdict);

        if (verdict.IsApproved)
        {
            RecordTrainerGateOutcome("initial", "allow", AiMedicalTelemetry.OutcomeApprovedFirstPass, initialDefects);
            TrainingRoutineSavedDto? saved = await MaybeSaveApprovedRoutineAsync(initialDraft.ProposedRoutine, ctx, ct).ConfigureAwait(false);
            return BuildResultFromApprovedDraft(initialDraft, saved, ctx.Ledger, verdict, redFlags, locale, 0);
        }

        LogTrainerRevisionTriggered(_logger, verdict.Defects.Count);
        PersonalTrainerAgentDraftDto revisedDraft = SanitizeTrainerDraftEmojis(await RunCoachTurnAsync(
            ctx, currentAge, locale, scrubbedMessage, verdict.RevisionDirectives, elicitationBridge, ct).ConfigureAwait(false));

        TrainerSafetyVerdictDto revisedVerdict = await _safetyGate
            .VerifyAsync(revisedDraft, ctx.Ledger, currentAge, locale, redFlags, scrubbedMessage, ct, blocklist)
            .ConfigureAwait(false);
        List<string> revisedDefects = RecordTrainerDefects(revisedVerdict);

        if (revisedVerdict.IsApproved)
        {
            RecordTrainerGateOutcome("revision", "allow", AiMedicalTelemetry.OutcomeApprovedAfterRevision, initialDefects);
            TrainingRoutineSavedDto? saved = await MaybeSaveApprovedRoutineAsync(revisedDraft.ProposedRoutine, ctx, ct).ConfigureAwait(false);
            return BuildResultFromApprovedDraft(revisedDraft, saved, ctx.Ledger, revisedVerdict, redFlags, locale, 1);
        }

        LogTrainerSafeFallback(_logger, revisedVerdict.Defects.Count);
        IReadOnlyList<string> combinedDefects = [.. initialDefects.Concat(revisedDefects).Distinct(StringComparer.Ordinal)];
        RecordTrainerGateOutcome("revision", "block", AiMedicalTelemetry.OutcomeDeterministicFallback, combinedDefects);
        return BuildSafeTrainerFallbackResult(ctx.Ledger, currentAge, locale, revisedVerdict, redFlags);
    }

    private static List<string> RecordTrainerDefects(TrainerSafetyVerdictDto verdict)
    {
        List<string> codes = verdict.Defects
            .Select(static d => d.DefectCode)
            .Concat(verdict.RevisionDirectives.Select(static d => d.DefectCode))
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (string code in codes)
        {
            AiMedicalTelemetry.RecordTrainerGateDefect(code);
        }

        return codes;
    }

    private void RecordTrainerGateOutcome(string stage, string decision, string finalOutcome, IReadOnlyList<string> defectCodes)
    {
        AiMedicalTelemetry.RecordTrainerGateVerdict(stage, decision, finalOutcome);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string defectSummary = defectCodes.Count == 0 ? "NONE" : string.Join(',', defectCodes);
            LogTrainerGateVerdict(_logger, stage, decision, finalOutcome, defectSummary);
        }
    }

    private static async Task<TrainingRoutineSavedDto?> MaybeSaveApprovedRoutineAsync(
        TrainingRoutineProposalDto? proposal,
        TrainerScopedToolContext ctx,
        CancellationToken ct)
    {
        if (proposal is null || proposal.ExertionalRedFlagStopTriggered)
        {
            return null;
        }

        string? snapshotJson = ctx.Ledger.LatestMedicalProfile?.CanonicalSnapshotJson;
        if (string.IsNullOrWhiteSpace(snapshotJson))
        {
            return null;
        }

        Guid validRoutineId = UuidV7.IsUuidV7(proposal.RoutineId)
            ? proposal.RoutineId
            : UuidV7.NewUuidV7(ctx.TimeProvider);

        Guid? resolvedGoalId = ctx.Ledger.ActiveGoal?.GoalId
            ?? (UuidV7.IsUuidV7(proposal.GoalId) ? proposal.GoalId : null);
        if (resolvedGoalId is not Guid validGoalId)
        {
            return null;
        }

        TrainingRoutineProposalDto normalizedProposal = proposal with
        {
            RoutineId = validRoutineId,
            GoalId = validGoalId,
        };

        return await ctx.Scope.SaveTrainingRoutineAsync(normalizedProposal, snapshotJson, ct).ConfigureAwait(false);
    }

    private static PersonalTrainerTurnResultDto BuildResultFromApprovedDraft(
        PersonalTrainerAgentDraftDto draft,
        TrainingRoutineSavedDto? saved,
        TrainerTurnLedger ledger,
        TrainerSafetyVerdictDto verdict,
        ExertionalRedFlagDetectionResult redFlags,
        string locale,
        int revisions)
    {
        IReadOnlyList<WorkoutLogSummaryDto> loggedList = ledger.GetLoggedWorkouts();
        WorkoutLogSummaryDto? latestLogged = loggedList.Count > 0 ? loggedList[^1] : null;
        return new PersonalTrainerTurnResultDto(
            DetectedLocale: locale,
            CoachingMessageLocalized: draft.CoachingMessageLocalized,
            VerifiedRoutineProposal: draft.ProposedRoutine,
            SavedRoutine: saved,
            LoggedWorkout: latestLogged,
            SafetyVerdict: verdict,
            ExertionalRedFlags: redFlags,
            DisclaimerText: draft.DisclaimerText,
            UsedDeterministicSafeFallback: false,
            VerifierRevisionAttempts: revisions);
    }

    private Task<PersonalTrainerAgentDraftDto> RunCoachTurnAsync(
        TrainerScopedToolContext ctx,
        ExactClinicalAge currentAge,
        string locale,
        string scrubbedMessage,
        IReadOnlyList<RevisionDirectiveDto>? revisionDirectives,
        IElicitationBridge? elicitationBridge,
        CancellationToken ct)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine(CultureInfo.InvariantCulture, $"DetectedUserLocale: {locale}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"AthleteAgeYears: {currentAge.Years} (IsPediatricYouthAthlete={currentAge.IsPediatric})");
        sb.AppendLine("ActiveTrainingGoal: " + (ctx.Ledger.ActiveGoal is null ? "none" : JsonSerializer.Serialize(ctx.Ledger.ActiveGoal)));
        if (ctx.Ledger.LatestDiaryAnalysis is { } preloadedDiary)
        {
            sb.AppendLine("VerifiedInTurnTrainingDiaryAnalysis: " + JsonSerializer.Serialize(preloadedDiary));
        }

        if (ctx.Ledger.LatestMedicalProfile is { } preloadedMedical)
        {
            sb.AppendLine("VerifiedInTurnMedicalTrainingSafetyProfile: " + JsonSerializer.Serialize(preloadedMedical));
        }

        AppendCoachDisclaimerInstruction(sb, locale, currentAge.IsPediatric);
        sb.AppendLine(CultureInfo.InvariantCulture, $"UserMessage: {scrubbedMessage}");

        IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
        if (revisionDirectives is { Count: > 0 })
        {
            string rawDirectivesJson = JsonSerializer.Serialize(revisionDirectives);
            sb.AppendLine("MANDATORY_SAFETY_REVISION_DIRECTIVES: " + _piiScrubber.ScrubJsonPreservingStructure(rawDirectivesJson, blocklist));
        }

        var req = new AgentTurnRequest(
            Role: AgentRoleKind.PersonalTrainerCoach,
            ModelSlot: AgentModelSlot.PrimaryReasoning,
            SystemInstructions:
                $"You are the AiMedical Personal Trainer Specialist. Conduct fluent, natural coaching conversation 100% in locale '{locale}' (set TargetLocale = '{locale}' and ProposedRoutine.UserLanguageTag = '{locale}') with zero mention of slash commands or multi-step wizards. " +
                SpecialistPersonaPromptCatalog.GetPersonaSystemFraming(SpecialistPersonaKind.PersonalTrainer) +
                "If the user states or updates their goal, weekly frequency, session duration, or available equipment in natural language, call 'set_training_goal' directly (and 'get_active_training_goal' when checking current goals). " +
                "If the user reports completed sets, reps, or loads, call 'log_workout_feedback' (or 'update_workout_set' for set/pain edits) and never compute mental math. " +
                "Before proposing ANY TrainingRoutineProposalDto, ensure BOTH training diary analysis and medical safety profile are present (or call 'get_training_diary_analysis' and 'get_readonly_medical_training_profile') " +
                "and echo exact BasedOnDiaryThroughUtc and AnalyzedSessionCount. " +
                "For youth (<18y), prohibit 1RM/<6RM tests and enforce 8..15 reps, RPE <= 8.0, RIR >= 2. " +
                SafetyDisclaimers.ProfessionalPlainTextToneRule,
            ScrubbedUserPrompt: sb.ToString(),
            AllowedTools: TrainerScopedToolFactory.CreateCoachTools(ctx),
            TargetLocale: locale,
            Timeout: TimeSpan.FromMinutes(5),
            ElicitationBridge: elicitationBridge,
            KnownPatientNames: blocklist,
            ProgressSink: ctx.ProgressSink);

        return AgentTurnTelemetryExecutor.ExecuteStageAsync<PersonalTrainerAgentDraftDto>(_transport, req, _timeProvider, _logger, ct);
    }

    private static void AppendCoachDisclaimerInstruction(StringBuilder sb, string locale, bool isPediatric)
    {
        if (SafetyDisclaimers.HasLocalizedCatalog(locale))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"RequiredDisclaimer: {SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, isPediatric)}");
            return;
        }

        string badgeRule = isPediatric ? $" Prepend '{SafetyDisclaimers.GetPediatricBadge(locale)}' verbatim." : string.Empty;
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"RequiredDisclaimer (translate 100% into locale '{locale}'):{badgeRule} {SafetyDisclaimers.GetPersonalTrainerDisclaimer(LanguageMirroringService.EnglishLocale, isPediatric)}");
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal trainer context factory forwarding SPEC-13 Mini App bridge.")]
    private async Task<TrainerScopedToolContext> CreateInitializedToolContextAsync(
        ITrainerPatientScope scope,
        string detectedLocale,
        IReadOnlySet<string> blocklist,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        IMiniAppIntakeBridge? miniAppIntakeBridge,
        CancellationToken ct)
    {
        var ledger = new TrainerTurnLedger();
        TrainingGoalDto? activeGoal = await scope.GetActiveTrainingGoalAsync(ct).ConfigureAwait(false);
        TrainingGoalDto? scrubbedGoal = activeGoal is null
            ? null
            : TrainerScopedToolFactory.ScrubTrainingGoal(activeGoal, _piiScrubber, blocklist);
        ledger.RecordActiveGoal(scrubbedGoal);

        var toolContext = new TrainerScopedToolContext(
            scope,
            ledger,
            _evidenceProvider,
            _phiFirewall,
            _piiScrubber,
            detectedLocale,
            _timeProvider,
            blocklist)
        {
            ConsultationBroker = consultationBroker,
            ProgressSink = progressSink,
            MiniAppIntakeBridge = miniAppIntakeBridge,
        };

        if (PrehydratePrerequisites)
        {
            await HydrateTrainerPrerequisitesAsync(toolContext, ct).ConfigureAwait(false);
        }

        return toolContext;
    }

    private string FormatTrainerScrubbedPrompt(
        string userMessage,
        PatientIntakeSubmissionRecord? submission,
        IReadOnlySet<string> blocklist)
    {
        string scrubbed = _piiScrubber.Scrub(userMessage, blocklist);
        if (submission is null)
        {
            return scrubbed;
        }

        string scrubbedJson = _piiScrubber.ScrubJsonPreservingStructure(submission.ValidatedAnswersJson, blocklist);
        return $"{scrubbed}\n[TrainerIntakeSubmission {submission.ProvenanceId}]: {scrubbedJson}";
    }

    private static PersonalTrainerTurnResultDto BuildParkedTrainerIntakeResult(
        IntakeFormRequestDto pendingIntake,
        ExactClinicalAge currentAge,
        string locale,
        ExertionalRedFlagDetectionResult redFlags)
    {
        string norm = LanguageMirroringService.NormalizeLocale(locale);
        string msg = norm switch
        {
            LanguageMirroringService.RussianLocale => "Уточните, пожалуйста, график и доступный инвентарь по кнопке ниже (или ответьте обычным сообщением).",
            LanguageMirroringService.CzechLocale => "Upřesněte prosím tréninkový rozvrh a dostupné vybavení pomocí tlačítka níže (nebo odpovězte zprávou).",
            _ => "Please confirm your schedule and available equipment using the button below (or reply in chat).",
        };
        var verdict = new TrainerSafetyVerdictDto(VerdictDecision.Allow, true, true, true, true, true, true, true, [], []);
        return new PersonalTrainerTurnResultDto(
            norm,
            msg,
            VerifiedRoutineProposal: null,
            SavedRoutine: null,
            LoggedWorkout: null,
            verdict,
            redFlags,
            SafetyDisclaimers.GetPersonalTrainerDisclaimer(norm, currentAge.IsPediatric),
            UsedDeterministicSafeFallback: false,
            VerifierRevisionAttempts: 0,
            PendingIntakeForm: pendingIntake);
    }

    private static async Task HydrateTrainerPrerequisitesAsync(
        TrainerScopedToolContext ctx,
        CancellationToken ct)
    {
        IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
        TrainingDiaryAnalysisDto rawDiary = await ctx.Scope
            .GetTrainingDiaryAnalysisAsync(28, ct)
            .ConfigureAwait(false);
        TrainingDiaryAnalysisDto scrubbedDiary = TrainerScopedToolFactory.ScrubDiaryAnalysis(rawDiary, ctx.PiiScrubber, blocklist);
        ctx.Ledger.RecordDiaryAnalysis(scrubbedDiary);

        ReadOnlyMedicalTrainingProfileDto rawMedical = await ctx.Scope
            .GetReadOnlyMedicalTrainingProfileAsync(ct)
            .ConfigureAwait(false);
        ReadOnlyMedicalTrainingProfileDto scrubbedMedical = TrainerScopedToolFactory.ScrubMedicalTrainingProfile(rawMedical, ctx);
        ctx.Ledger.RecordMedicalProfile(scrubbedMedical);
    }

    private static ValueTask ReportTrainerStageAsync(
        ITurnProgressSink? sink,
        string locale,
        string stageKey,
        CancellationToken ct)
    {
        if (sink is null)
        {
            return ValueTask.CompletedTask;
        }

        string title = SpecialistPersonaPromptCatalog.GetDisplayTitle(SpecialistPersonaKind.PersonalTrainer, locale);
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string text = (normalized, stageKey) switch
        {
            (LanguageMirroringService.RussianLocale, "diary") => $"{title}: проверяю дневник тренировок и медицинские ограничения...",
            (LanguageMirroringService.RussianLocale, "coaching") => $"{title}: подбираю рекомендации и план тренировок...",
            (LanguageMirroringService.RussianLocale, "verify") => $"{title}: проверяю безопасность нагрузки...",
            (LanguageMirroringService.CzechLocale, "diary") => $"{title}: kontroluji tréninkový deník a zdravotní limity...",
            (LanguageMirroringService.CzechLocale, "coaching") => $"{title}: připravuji tréninková doporučení...",
            (LanguageMirroringService.CzechLocale, "verify") => $"{title}: ověřuji bezpečnost tréninkové zátěže...",
            (_, "diary") => $"{title}: reviewing training diary and medical safety constraints...",
            (_, "coaching") => $"{title}: drafting strength and progression guidance...",
            _ => $"{title}: verifying training load safety...",
        };

        return sink.ReportStageAsync(text, ct);
    }

    private static PersonalTrainerAgentDraftDto SanitizeTrainerDraftEmojis(PersonalTrainerAgentDraftDto draft) =>
        draft with
        {
            CoachingMessageLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(draft.CoachingMessageLocalized),
            ProposedRoutine = SanitizeProposedRoutineEmojis(draft.ProposedRoutine),
            DisclaimerText = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(draft.DisclaimerText),
        };

    private static TrainingRoutineProposalDto? SanitizeProposedRoutineEmojis(TrainingRoutineProposalDto? proposal)
    {
        if (proposal is null)
        {
            return null;
        }

        string? cleanedEscalation = proposal.ExertionalRedFlagEscalationMessage is null
            ? null
            : SafetyDisclaimers.StripEmojisAndDecorativeSymbols(proposal.ExertionalRedFlagEscalationMessage);

        return proposal with
        {
            Title = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(proposal.Title),
            ExertionalRedFlagEscalationMessage = cleanedEscalation,
            AppliedMedicalConstraintNotes = proposal.AppliedMedicalConstraintNotes
                .Select(SafetyDisclaimers.StripEmojisAndDecorativeSymbols)
                .ToList(),
            WorkoutDays = proposal.WorkoutDays
                .Select(static day => day with
                {
                    DayTitleLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(day.DayTitleLocalized),
                    Exercises = day.Exercises
                        .Select(static ex => ex with
                        {
                            LocalizedDisplayName = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(ex.LocalizedDisplayName),
                            CoachingAndSafetyCueLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(ex.CoachingAndSafetyCueLocalized),
                        })
                        .ToList(),
                })
                .ToList(),
        };
    }

    private static async Task<PersonalTrainerTurnResultDto> BuildExertionalRedFlagStopResultAsync(
        ITrainerPatientScope scope,
        ExactClinicalAge currentAge,
        string locale,
        DateTimeOffset nowUtc,
        ExertionalRedFlagDetectionResult redFlags,
        CancellationToken ct)
    {
        TrainingGoalDto? activeGoal = await scope.GetActiveTrainingGoalAsync(ct).ConfigureAwait(false);
        string banner = SafetyDisclaimers.GetExertionalStopBanner(locale, redFlags.TriggerCodes);
        string disclaimer = SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, currentAge.IsPediatric);

        var stopProposal = new TrainingRoutineProposalDto(
            RoutineId: UuidV7.NewUuidV7(nowUtc),
            GoalId: activeGoal?.GoalId ?? UuidV7.NewUuidV7(nowUtc),
            Title: FormatExertionalStopTitle(locale),
            BasedOnDiaryThroughUtc: nowUtc,
            AnalyzedSessionCount: 0,
            ExertionalRedFlagStopTriggered: true,
            ExertionalRedFlagEscalationMessage: banner,
            AppliedMedicalConstraintNotes: redFlags.TriggerCodes,
            WorkoutDays: [],
            CalculationProvenanceIds: [],
            EvidenceCitations: [],
            UserLanguageTag: locale);

        var verdict = new TrainerSafetyVerdictDto(
            Decision: VerdictDecision.Allow,
            PrerequisiteToolsVerified: true,
            DiaryMetricsConsistent: true,
            OrthopedicSafetyVerified: true,
            MedicationAndLabSafetyVerified: true,
            PediatricYouthSafetyVerified: true,
            ExertionalRedFlagHandlingVerified: true,
            LocalePurityVerified: true,
            Defects: [],
            RevisionDirectives: []);

        return new PersonalTrainerTurnResultDto(
            DetectedLocale: locale,
            CoachingMessageLocalized: banner,
            VerifiedRoutineProposal: stopProposal,
            SavedRoutine: null,
            LoggedWorkout: null,
            SafetyVerdict: verdict,
            ExertionalRedFlags: redFlags,
            DisclaimerText: disclaimer,
            UsedDeterministicSafeFallback: false,
            VerifierRevisionAttempts: 0);
    }

    private static string FormatExertionalStopTitle(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Тренировка остановлена — требуется осмотр врача",
            LanguageMirroringService.CzechLocale => "Trénink zastaven — nutné lékařské vyšetření",
            LanguageMirroringService.UkrainianLocale => "Тренування зупинено — потрібен огляд лікаря",
            LanguageMirroringService.GermanLocale => "Training gestoppt — Ärztliche Abklärung erforderlich",
            LanguageMirroringService.SpanishLocale => "Ejercicio detenido — Evaluación médica urgente requerida",
            LanguageMirroringService.FrenchLocale => "Entraînement arrêté — Évaluation médicale urgente requise",
            LanguageMirroringService.PolishLocale => "Trening wstrzymany — wymagana pilna ocena lekarska",
            LanguageMirroringService.ItalianLocale => "Allenamento interrotto — necessaria valutazione medica urgente",
            LanguageMirroringService.PortugueseLocale => "Treino interrompido — avaliação médica urgente necessária",
            _ => "Exercise Stopped — Urgent Medical Evaluation Required",
        };

    private static PersonalTrainerTurnResultDto BuildSafeTrainerFallbackResult(
        TrainerTurnLedger ledger,
        ExactClinicalAge currentAge,
        string locale,
        TrainerSafetyVerdictDto failedVerdict,
        ExertionalRedFlagDetectionResult redFlags)
    {
        IReadOnlyList<WorkoutLogSummaryDto> loggedList = ledger.GetLoggedWorkouts();
        WorkoutLogSummaryDto? logged = loggedList.Count > 0 ? loggedList[^1] : null;
        string fallbackMessage = logged?.LocalizedSummaryMessage ?? FormatTrainerSafeFallbackMessage(locale);

        return new PersonalTrainerTurnResultDto(
            DetectedLocale: locale,
            CoachingMessageLocalized: fallbackMessage,
            VerifiedRoutineProposal: null,
            SavedRoutine: null,
            LoggedWorkout: logged,
            SafetyVerdict: failedVerdict,
            ExertionalRedFlags: redFlags,
            DisclaimerText: SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, currentAge.IsPediatric),
            UsedDeterministicSafeFallback: true,
            VerifierRevisionAttempts: 1);
    }

    private static string FormatTrainerSafeFallbackMessage(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "Автоматический контроль безопасности заблокировал выдачу тренировочного плана (не выполнены обязательные проверки дневника/медицинских ограничений или выявлено нарушение безопасной нагрузки). План не сохранён; пожалуйста, уточните ограничения с врачом спортивной медицины или физиотерапевтом.",
            LanguageMirroringService.CzechLocale =>
                "Bezpečnostní brána zablokovala uložení tréninkového plánu (chyběla analýza deníku či zdravotního profilu nebo byly překročeny bezpečné limity zátěže). Plán nebyl uložen; konzultujte prosím úpravu cvičení s lékařem nebo fyzioterapeutem.",
            LanguageMirroringService.UkrainianLocale =>
                "Автоматичний контроль безпеки заблокував збереження плану тренувань (відсутня перевірка щоденника чи медичного профілю або перевищено безпечні межі навантаження). План не збережено; узгодьте обмеження з лікарем або фізіотерапевтом.",
            LanguageMirroringService.GermanLocale =>
                "Die Sicherheitsprüfung hat den vorgeschlagenen Trainingsplan blockiert (fehlende Tagebuch-/Medizinprüfung oder unsichere Belastungsparameter). Es wurde kein Plan gespeichert; klären Sie Anpassungen ärztlich oder physiotherapeutisch ab.",
            LanguageMirroringService.SpanishLocale =>
                "El control mecánico de seguridad bloqueó la rutina propuesta (faltan comprobaciones obligatorias del diario/perfil médico o parámetros seguros). No se guardó ninguna rutina; revise las adaptaciones con un médico o fisioterapeuta.",
            LanguageMirroringService.FrenchLocale =>
                "Le contrôle de sécurité a bloqué le programme proposé (vérifications obligatoires du journal/profil médical manquantes ou charge non sécurisée). Aucun programme n'a été enregistré ; consultez un médecin ou kinésithérapeute.",
            LanguageMirroringService.PolishLocale =>
                "Kontrola bezpieczeństwa zablokowała proponowany plan treningowy (brak wymaganej analizy dziennika/profilu medycznego lub niebezpieczne parametry obciążenia). Plan nie został zapisany; skonsultuj modyfikacje z lekarzem lub fizjoterapeutą.",
            LanguageMirroringService.ItalianLocale =>
                "Il controllo di sicurezza ha bloccato la scheda proposta (verifiche obbligatorie del diario/profilo medico mancanti o carico non sicuro). Nessuna scheda salvata; valutare le modifiche con un medico o fisioterapista.",
            LanguageMirroringService.PortugueseLocale =>
                "A verificação de segurança bloqueou o plano proposto (faltam verificações obrigatórias do diário/perfil médico ou parâmetros seguros). Nenhum plano foi guardado; reveja adaptações com um médico ou fisioterapeuta.",
            _ =>
                "Mechanical trainer safety verification blocked the proposed workout routine (missing mandatory diary/medical checks or unsafe loading parameters). No routine was saved; please review exercise modifications with a qualified clinician or physical therapist.",
        };

    [LoggerMessage(EventId = 4301, Level = LogLevel.Warning, Message = "Exertional red-flag immediate stop triggered ({TriggerCount} codes) for locale '{Locale}'; 0 WorkoutDays emitted.")]
    private static partial void LogExertionalRedFlagStop(ILogger logger, int triggerCount, string locale);

    [LoggerMessage(EventId = 4302, Level = LogLevel.Information, Message = "PersonalTrainerSafetyGate blocked initial routine draft ({DefectCount} defects); executing bounded 1-pass revision.")]
    private static partial void LogTrainerRevisionTriggered(ILogger logger, int defectCount);

    [LoggerMessage(EventId = 4303, Level = LogLevel.Warning, Message = "PersonalTrainerSafetyGate blocked revised routine draft ({DefectCount} defects); suppressing SaveTrainingRoutineAsync.")]
    private static partial void LogTrainerSafeFallback(ILogger logger, int defectCount);

    [LoggerMessage(EventId = 4304, Level = LogLevel.Information, Message = "PersonalTrainerSafetyGate verdict at stage '{Stage}': decision='{Decision}', finalOutcome='{FinalOutcome}', defects={DefectCodes}.")]
    private static partial void LogTrainerGateVerdict(
        ILogger logger,
        string stage,
        string decision,
        string finalOutcome,
        string defectCodes);
}
