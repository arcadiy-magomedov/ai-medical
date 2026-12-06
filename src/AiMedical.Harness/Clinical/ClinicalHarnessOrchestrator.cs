using System.Globalization;
using System.Text;
using System.Text.Json;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Steward;
using AiMedical.Domain.Ui;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Observability;
using AiMedical.Harness.Security;
using AiMedical.Harness.Steward;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Production MARC multi-specialist clinical orchestrator enforcing civil PII scrubbing, acute emergency short-circuiting,
/// zero-mental-math <c>AiMedical.ClinicalEngine</c> execution, automatic <c>Age &lt; 18y</c> Pediatrics activation,
/// cross-model <see cref="ClinicalEntailmentGate"/> verification, bounded 1-pass revision, and deterministic safe fallback.
/// </summary>
public sealed partial class ClinicalHarnessOrchestrator : IClinicalHarnessOrchestrator
{
    private readonly ICopilotAgentTransport _transport;
    private readonly IBiomedicalEvidenceProvider _evidenceProvider;
    private readonly IOutboundPhiQueryFirewall _phiFirewall;
    private readonly LlmPromptPiiScrubber _piiScrubber;
    private readonly LanguageMirroringService _languageMirroring;
    private readonly ClinicalEntailmentGate _entailmentGate;
    private readonly TimeProvider _timeProvider;
    private readonly ILoincRxNormCatalog? _ontologyCatalog;
    private readonly ILogger<ClinicalHarnessOrchestrator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClinicalHarnessOrchestrator"/> class.
    /// </summary>
    /// <param name="transport">Copilot SDK v2 or deterministic test transport.</param>
    /// <param name="evidenceProvider">PHI-firewalled biomedical evidence provider.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <param name="phiFirewall">Optional outbound PHI query firewall.</param>
    /// <param name="piiScrubber">Optional pre-inference civil PII scrubber.</param>
    /// <param name="languageMirroring">Optional locale detector and mirroring verifier.</param>
    /// <param name="ontologyCatalog">Optional LOINC/RxNorm local catalog.</param>
    /// <param name="logger">Optional PHI-safe logger.</param>
    public ClinicalHarnessOrchestrator(
        ICopilotAgentTransport transport,
        IBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider,
        IOutboundPhiQueryFirewall? phiFirewall = null,
        LlmPromptPiiScrubber? piiScrubber = null,
        LanguageMirroringService? languageMirroring = null,
        ILoincRxNormCatalog? ontologyCatalog = null,
        ILogger<ClinicalHarnessOrchestrator>? logger = null)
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
        _logger = logger ?? NullLogger<ClinicalHarnessOrchestrator>.Instance;
        _entailmentGate = new ClinicalEntailmentGate(_transport, _languageMirroring, _piiScrubber, _timeProvider, _logger);
        _ontologyCatalog = ontologyCatalog;
    }

    /// <summary>
    /// Gets or initializes an optional control-plane repository used to persist non-PHI telemetry events when invoked outside a host dispatch scope.
    /// </summary>
    public IControlPlaneRepository? ControlPlane { get; init; }

    /// <inheritdoc />
    public Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames: null, SpecialistPersonaKind.GeneralPhysician, consultationBroker: null, progressSink: null, ct);

    /// <inheritdoc />
    public Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames, SpecialistPersonaKind.GeneralPhysician, consultationBroker: null, progressSink: null, ct);

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit persona, local consultation broker, and streaming progress sink options on clinical turn orchestration.")]
    public Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ISpecialistConsultationBroker? consultationBroker = null,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            activePersona,
            consultationBroker,
            progressSink,
            imageAttachments: null,
            ct);

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit persona, local consultation broker, streaming progress sink, and multimodal image attachments on clinical turn orchestration.")]
    public Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        IReadOnlyList<AgentImageAttachment>? imageAttachments,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            activePersona,
            consultationBroker,
            progressSink,
            imageAttachments,
            miniAppIntakeBridge: null,
            resolvedIntakeSubmission: null,
            checkpointedTriagePlan: null,
            ct);

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit persona, consultation broker, progress sink, multimodal attachments, and SPEC-13 Mini App intake resumption parameters.")]
    public async Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        IReadOnlyList<AgentImageAttachment>? imageAttachments,
        IMiniAppIntakeBridge? miniAppIntakeBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission = null,
        ClinicalTriagePlanDto? checkpointedTriagePlan = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(userMessage);

        TelemetryPersistenceScope telemetryScope = AiMedicalTelemetry.BeginPersistenceScope(ControlPlane, _timeProvider);
        await using (telemetryScope.ConfigureAwait(false))
        {
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            PatientProfile profile = await scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
            ExactClinicalAge currentAge = profile.GetCurrentAge(_timeProvider);
            string detectedLocale = _languageMirroring.DetectUserTurnLocale(userMessage, scope.ExecutionScope.DetectedTurnLanguage);

            await ReportClinicalStageAsync(progressSink, detectedLocale, activePersona, "baseline", ct).ConfigureAwait(false);

            var ledger = new ClinicalTurnLedger();
            (ClinicalDataDomainAvailability dataAvailability, StewardClinicalPassportDto stewardPassport, IReadOnlySet<string> knownNames) =
                await HydrateDeterministicTurnBaselineAsync(scope, activePersona, profile, currentAge, nowUtc, userMessage, ledger, _piiScrubber, knownPatientNames, ct).ConfigureAwait(false);
            string scrubbedMessage = _piiScrubber.Scrub(userMessage, knownNames);
            CopilotSessionBinding sessionBinding = await EnsureSessionBindingCurrentAsync(scope, activePersona, currentAge, detectedLocale, nowUtc, ct).ConfigureAwait(false);
            ledger.RecordActiveCopilotSessionId(sessionBinding.CopilotSessionId);

            if (resolvedIntakeSubmission is not null)
            {
                ledger.RecordIntakeSubmission(resolvedIntakeSubmission, _piiScrubber, knownNames);
            }

            ClinicalRedFlagDetectionResult redFlags = ClinicalRedFlagDetector.Detect(
                userMessage, resolvedIntakeSubmission?.Payload, currentAge, ledger.ObservationsById.Values.ToList(), profile.DateOfBirth);
            RegisterRedFlagProvenance(redFlags, ledger);

            if (redFlags.HasAcuteSymptomRedFlag)
            {
                return RecordAndBuildEmergencyResult(redFlags, ledger, currentAge, detectedLocale);
            }

            var toolContext = CreateTurnToolContext(
                scope, ledger, knownNames, activePersona, detectedLocale, consultationBroker, progressSink, dataAvailability, stewardPassport, imageAttachments, miniAppIntakeBridge);

            return await RunMarcPipelineAsync(
                toolContext, profile, currentAge, detectedLocale, scrubbedMessage, redFlags, elicitationBridge, resolvedIntakeSubmission, checkpointedTriagePlan, ct).ConfigureAwait(false);
        }
    }

    private IReadOnlySet<string> ResolveTurnKnownPatientNames(
        PatientProfile profile,
        IReadOnlyList<ClinicalDocumentRecord> docs,
        IReadOnlyCollection<string>? knownPatientNames)
    {
        IEnumerable<string> profileAndDocumentNames = LlmPromptPiiScrubber
            .ExtractKnownPatientNames(profile)
            .Concat(docs.Where(static d => !string.IsNullOrWhiteSpace(d.ExtractedHeaderName)).Select(static d => d.ExtractedHeaderName!));
        return LlmPromptPiiScrubber.ExpandKnownPatientNames(
            profileAndDocumentNames,
            (knownPatientNames ?? []).Concat(_piiScrubber.BaselineKnownNames));
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal MARC pipeline runner coordinating triage, post-intake resume, lab analyst, specialists, and entailment gate.")]
    private async Task<ClinicalTurnResultDto> RunMarcPipelineAsync(
        ClinicalScopedToolContext ctx,
        PatientProfile initialProfile,
        ExactClinicalAge initialAge,
        string detectedLocale,
        string scrubbedMessage,
        ClinicalRedFlagDetectionResult redFlags,
        IElicitationBridge? elicitationBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission,
        ClinicalTriagePlanDto? checkpointedTriagePlan,
        CancellationToken ct)
    {
        ClinicalTriagePlanDto triage = checkpointedTriagePlan
            ?? await RunTriageStageAsync(ctx, initialProfile, initialAge, detectedLocale, scrubbedMessage, elicitationBridge, ct).ConfigureAwait(false);

        PatientProfile activeProfile = ctx.Ledger.LatestPatientProfile ?? initialProfile;
        ExactClinicalAge currentAge = activeProfile.GetCurrentAge(_timeProvider);

        if (TryHandleCapturedIntakeStageOutcome(
            ctx, triage, activeProfile, currentAge, detectedLocale, scrubbedMessage, ref redFlags, out string? syncIntakeSuffix, out ClinicalTurnResultDto? parkedOrEmergency))
        {
            return parkedOrEmergency!;
        }

        string enrichedPrompt = await ResolveEnrichedClinicalPromptAsync(
            triage, scrubbedMessage, detectedLocale, ctx.KnownPatientNames, elicitationBridge, resolvedIntakeSubmission, syncIntakeSuffix, ct)
            .ConfigureAwait(false);

        LabAnalystReportDto labReport = await RunLabAndInitialEvidenceStageAsync(ctx, triage, currentAge, detectedLocale, enrichedPrompt, ct)
            .ConfigureAwait(false);

        List<ClinicalSpecialistKind> specialists = ResolveSpecialists(
            triage.SelectedSpecialists,
            currentAge,
            ctx.ActivePersona,
            hasImageAttachments: ctx.ImageAttachments is { Count: > 0 });
        IEnumerable<string> remainingQueries = labReport.CanonicalEvidenceQueries
            .Except(triage.CanonicalEvidenceQueries, StringComparer.OrdinalIgnoreCase);
        await PrefetchSafeEvidenceAsync(remainingQueries, currentAge, ctx, ct).ConfigureAwait(false);

        await ReportClinicalStageAsync(ctx.ProgressSink, detectedLocale, ctx.ActivePersona, "specialists", ct).ConfigureAwait(false);
        SpecialistOpinionDto[] opinions = await DispatchSpecialistsParallelAsync(specialists, ctx, currentAge, detectedLocale, enrichedPrompt, labReport, ct).ConfigureAwait(false);

        activeProfile = ctx.Ledger.LatestPatientProfile ?? activeProfile;
        currentAge = activeProfile.GetCurrentAge(_timeProvider);

        await ReportClinicalStageAsync(ctx.ProgressSink, detectedLocale, ctx.ActivePersona, "synthesis", ct).ConfigureAwait(false);
        GroundedClinicalAdviceDto rawCandidate = await RunSynthesisStageAsync(
            ctx, activeProfile, currentAge, detectedLocale, enrichedPrompt, redFlags, labReport, opinions, revisionDirectives: null, ct)
            .ConfigureAwait(false);
        GroundedClinicalAdviceDto candidate = SanitizeClinicalAdviceEmojis(MergeRecordedReferrals(rawCandidate, ctx));

        await ReportClinicalStageAsync(ctx.ProgressSink, detectedLocale, ctx.ActivePersona, "verify", ct).ConfigureAwait(false);
        return await VerifyWithBoundedRevisionOrFallbackAsync(
            candidate, ctx, activeProfile, currentAge, detectedLocale, enrichedPrompt, redFlags, labReport, opinions, specialists, ct)
            .ConfigureAwait(false);
    }

    private async Task<LabAnalystReportDto> RunLabAndInitialEvidenceStageAsync(
        ClinicalScopedToolContext ctx,
        ClinicalTriagePlanDto triage,
        ExactClinicalAge currentAge,
        string detectedLocale,
        string enrichedPrompt,
        CancellationToken ct)
    {
        bool hasVaultLabsOrDocs = ctx.Ledger.ObservationsById.Count > 0
            || ctx.Ledger.ActiveSeriesObservationsById.Count > 0
            || ctx.Ledger.DocumentsById.Count > 0;
        Task<LabAnalystReportDto> labTask = hasVaultLabsOrDocs
            ? RunLabAnalystStageAsync(ctx, currentAge, detectedLocale, enrichedPrompt, ct)
            : Task.FromResult(new LabAnalystReportDto([], [], [], [], []));
        Task triageEvidenceTask = PrefetchSafeEvidenceAsync(triage.CanonicalEvidenceQueries, currentAge, ctx, ct);
        if (hasVaultLabsOrDocs)
        {
            await ReportClinicalStageAsync(ctx.ProgressSink, detectedLocale, ctx.ActivePersona, "labs", ct).ConfigureAwait(false);
        }

        await Task.WhenAll(labTask, triageEvidenceTask).ConfigureAwait(false);
        return await labTask.ConfigureAwait(false);
    }

    private async Task<ClinicalTurnResultDto> VerifyWithBoundedRevisionOrFallbackAsync(
        GroundedClinicalAdviceDto initialCandidate,
        ClinicalScopedToolContext ctx,
        PatientProfile activeProfile,
        ExactClinicalAge currentAge,
        string detectedLocale,
        string enrichedPrompt,
        ClinicalRedFlagDetectionResult redFlags,
        LabAnalystReportDto labReport,
        IReadOnlyList<SpecialistOpinionDto> opinions,
        IReadOnlyList<ClinicalSpecialistKind> specialists,
        CancellationToken ct)
    {
        EntailmentVerdictDto verdict = await _entailmentGate
            .VerifyAsync(initialCandidate, ctx.Ledger, currentAge, detectedLocale, redFlags, enrichedPrompt, ct, ctx.KnownPatientNames)
            .ConfigureAwait(false);
        IReadOnlyList<string> initialDefects = RecordClinicalDefects(verdict);

        if (verdict.IsApproved)
        {
            RecordClinicalGateOutcome("initial", "allow", AiMedicalTelemetry.OutcomeApprovedFirstPass, initialCandidate, verdict, initialDefects);
            return new ClinicalTurnResultDto(initialCandidate, verdict, redFlags, specialists, false, 0);
        }

        LogRevisionTriggered(_logger, verdict.RevisionDirectives.Count);
        GroundedClinicalAdviceDto rawRevised = await RunSynthesisStageAsync(
            ctx, activeProfile, currentAge, detectedLocale, enrichedPrompt, redFlags, labReport, opinions, verdict.RevisionDirectives, ct)
            .ConfigureAwait(false);
        GroundedClinicalAdviceDto revised = SanitizeClinicalAdviceEmojis(MergeRecordedReferrals(rawRevised, ctx));

        EntailmentVerdictDto revisedVerdict = await _entailmentGate
            .VerifyAsync(revised, ctx.Ledger, currentAge, detectedLocale, redFlags, enrichedPrompt, ct, ctx.KnownPatientNames)
            .ConfigureAwait(false);
        IReadOnlyList<string> revisedDefects = RecordClinicalDefects(revisedVerdict);

        if (revisedVerdict.IsApproved)
        {
            RecordClinicalGateOutcome("revision", "allow", AiMedicalTelemetry.OutcomeApprovedAfterRevision, revised, revisedVerdict, initialDefects);
            return new ClinicalTurnResultDto(revised, revisedVerdict, redFlags, specialists, false, 1);
        }

        LogDeterministicFallback(_logger, revisedVerdict.RevisionDirectives.Count);
        IReadOnlyList<string> allDefects = [.. initialDefects.Concat(revisedDefects).Distinct(StringComparer.Ordinal)];
        RecordClinicalGateOutcome("revision", "block", AiMedicalTelemetry.OutcomeDeterministicFallback, revised, revisedVerdict, allDefects);
        GroundedClinicalAdviceDto safeFallback = BuildDeterministicSafeFallbackAdvice(ctx.Ledger, currentAge, detectedLocale, redFlags);
        return new ClinicalTurnResultDto(safeFallback, revisedVerdict, redFlags, specialists, true, 1);
    }

    private static List<string> RecordClinicalDefects(EntailmentVerdictDto verdict)
    {
        List<string> codes = verdict.RevisionDirectives
            .Select(static d => d.DefectCode)
            .Concat(verdict.ClaimVerdicts.Where(static c => c.Verdict != EntailmentOutcome.Entailed).Select(static c => c.DefectCode ?? "UNENTAILED_CLAIM"))
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (string code in codes)
        {
            AiMedicalTelemetry.RecordClinicalGateDefect(code);
        }

        return codes;
    }

    private void RecordClinicalGateOutcome(
        string stage,
        string decision,
        string finalOutcome,
        GroundedClinicalAdviceDto candidate,
        EntailmentVerdictDto verdict,
        IReadOnlyList<string> defectCodes)
    {
        double ratio = ComputeClaimGroundingRatio(candidate, verdict);
        AiMedicalTelemetry.RecordClaimGroundingRatio(ratio);
        AiMedicalTelemetry.RecordClinicalGateVerdict(stage, decision, finalOutcome);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string defectSummary = defectCodes.Count == 0 ? "NONE" : string.Join(',', defectCodes);
            LogClinicalGateVerdict(_logger, stage, decision, finalOutcome, ratio, defectSummary);
        }
    }

    private static double ComputeClaimGroundingRatio(
        GroundedClinicalAdviceDto candidate,
        EntailmentVerdictDto verdict)
    {
        if (candidate.Claims.Count == 0)
        {
            return 0.0;
        }

        HashSet<Guid> entailedIds = verdict.ClaimVerdicts
            .Where(static c => c.Verdict == EntailmentOutcome.Entailed)
            .Select(static c => c.ClaimId)
            .ToHashSet();

        int groundedAndEntailed = candidate.Claims.Count(c => c.HasGroundingBinding && entailedIds.Contains(c.ClaimId));
        return (double)groundedAndEntailed / candidate.Claims.Count;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal deterministic baseline & specialty dossier hydration.")]
    private async Task<(ClinicalDataDomainAvailability Availability, StewardClinicalPassportDto Passport, IReadOnlySet<string> KnownNames)> HydrateDeterministicTurnBaselineAsync(
        IPatientClinicalScope scope,
        SpecialistPersonaKind activePersona,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        DateTimeOffset nowUtc,
        string rawUserMessage,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct)
    {
        ledger.RecordPatientProfile(profile);

        Task<IReadOnlyList<ClinicalDocumentRecord>> docsTask = scope.GetClinicalDocumentsAsync(100, ct);
        Task<IReadOnlyList<LabObservationRecord>> labsTask = scope.GetLabObservationsAsync(null, null, null, 100, ct);
        Task<IReadOnlyList<MedicationRegimenRecord>> medsTask = scope.GetMedicationsAsync(false, nowUtc, ct);
        Task<IReadOnlyList<AnthropometricEntry>> anthroTask = scope.GetAnthropometricsAsync(null, null, 20, ct);
        Task<IReadOnlyList<SymptomEpisodeRecord>> symptomsTask = scope.GetSymptomEpisodesAsync(true, 20, ct);
        Task<IReadOnlyList<ActiveSeriesObservationRecord>> v3SeriesTask = scope.QueryActiveSeriesObservationsAsync(null, null, null, int.MaxValue, ct);
        Task<IReadOnlyList<TimelineEventRecord>> v3EventsTask = scope.QueryTimelineEventsAsync(null, null, null, 5, ct);
        await Task.WhenAll(docsTask, labsTask, medsTask, anthroTask, symptomsTask, v3SeriesTask, v3EventsTask).ConfigureAwait(false);

        IReadOnlyList<ClinicalDocumentRecord> docs = await docsTask.ConfigureAwait(false);
        IReadOnlySet<string> knownNames = ResolveTurnKnownPatientNames(profile, docs, knownPatientNames);
        IReadOnlyList<LabObservationRecord> labs = await labsTask.ConfigureAwait(false);
        IReadOnlyList<MedicationRegimenRecord> meds = await medsTask.ConfigureAwait(false);
        IReadOnlyList<AnthropometricEntry> anthro = await anthroTask.ConfigureAwait(false);
        IReadOnlyList<SymptomEpisodeRecord> symptoms = await symptomsTask.ConfigureAwait(false);
        IReadOnlyList<ActiveSeriesObservationRecord> v3Series = await v3SeriesTask.ConfigureAwait(false);
        IReadOnlyList<TimelineEventRecord> v3Events = await v3EventsTask.ConfigureAwait(false);

        ledger.RecordObservations(labs);
        ledger.RecordActiveSeriesObservations(v3Series);
        ledger.RecordDocuments(docs);
        ledger.RecordMedications(meds);
        ledger.RecordAnthropometrics(anthro);
        ledger.RecordSymptoms(symptoms);

        PrecomputeBaselineCalculations(profile, currentAge, labs, meds, anthro, ledger, piiScrubber, knownNames);
        string specialtyDossier = await SpecialtyClinicalDossierBuilder
            .HydrateAndBuildAsync(scope, activePersona, profile, currentAge, labs, meds, anthro, nowUtc, rawUserMessage, ledger, piiScrubber, knownNames, ct)
            .ConfigureAwait(false);
        ledger.RecordSpecialtyDossier(specialtyDossier);

        StewardClinicalPassportDto passport = await StewardPassportCompiler
            .GetOrCompileCurrentPassportAsync(scope, profile, piiScrubber, nowUtc, ct)
            .ConfigureAwait(false);
        ledger.RecordStewardPassport(passport);

        var avail = new ClinicalDataDomainAvailability(
            HasHealthIndicators: labs.Count > 0 || symptoms.Count > 0 || v3Series.Count > 0,
            HasMedications: meds.Count > 0,
            HasTimelineEvents: v3Events.Count > 0,
            HasClinicalDocuments: docs.Count > 0);
        return (avail, passport, knownNames);
    }

    private static void PrecomputeBaselineCalculations(
        PatientProfile profile,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        IReadOnlyList<AnthropometricEntry> anthro,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames)
    {
        string ageBaselineProv = UuidV7.FormatCanonical(UuidV7.NewUuidV7(profile.UpdatedAtUtc));
        ledger.RecordCalculation(
            ageBaselineProv,
            string.Create(CultureInfo.InvariantCulture, $"ChronologicalAge({currentAge.Years}y {currentAge.Months}m, Mode={currentAge.Mode})"));

        AnthropometricEntry? latestAnthro = anthro.OrderByDescending(static a => a.MeasuredAtUtc).FirstOrDefault();
        if (latestAnthro is { WeightKg: not null, HeightCm: not null })
        {
            CalculationOutcome<BmiCalculationResult> bmi = ClinicalCalculators.ComputeBmi(
                latestAnthro.WeightKg.Value,
                latestAnthro.HeightCm.Value,
                currentAge,
                latestAnthro.WaistCm);
            ledger.RecordCalculation(
                bmi.CalculationProvenanceId,
                string.Create(CultureInfo.InvariantCulture, $"BMI({FormatInvariant(bmi.Value?.BmiKgPerM2)})"));

            if (currentAge.IsPediatric)
            {
                CalculationOutcome<PediatricBmiZScoreResult> z = ClinicalCalculators.ComputePediatricBmiZScore(
                    latestAnthro.WeightKg.Value,
                    latestAnthro.HeightCm.Value,
                    currentAge,
                    profile.SexAtBirth);
                ledger.RecordCalculation(
                    z.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"PediatricBmiZScore({FormatInvariant(z.Value?.ZScore)})"));
            }
        }

        EvaluateBaselineLabObservations(profile, labs, meds, latestAnthro?.HeightCm, ledger, piiScrubber, knownNames);
    }

    private static void EvaluateBaselineLabObservations(
        PatientProfile profile,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        decimal? latestHeightCm,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames)
    {
        foreach (LabObservationRecord obs in labs)
        {
            DateOnly obsDate = DateOnly.FromDateTime(obs.SpecimenCollectedAtUtc.UtcDateTime);
            ExactClinicalAge obsAge = profile.GetAgeAt(obsDate);

            CalculationOutcome<ReferenceIntervalEvaluationResult> interval = ReferenceIntervalEvaluator.EvaluateObservation(obs, obsAge, profile.SexAtBirth);
            string analyteLabel = obs.LoincCode?.Value ?? piiScrubber.Scrub(obs.RawAnalyteName, knownNames);
            ledger.RecordCalculation(
                interval.CalculationProvenanceId,
                string.Create(CultureInfo.InvariantCulture, $"RefInterval({analyteLabel}:{interval.Value?.Classification})"));

            CalculationOutcome<IReadOnlyList<LabInterferenceAlert>> interference = ClinicalCalculators.EvaluateLabInterferences(obs, meds);
            ledger.RecordCalculation(
                interference.CalculationProvenanceId,
                string.Create(CultureInfo.InvariantCulture, $"LabInterference({obs.LoincCode?.Value ?? "unmapped"})"));
            if (interference.Value is { Count: > 0 })
            {
                ledger.RecordInterferenceAlerts(interference.Value);
            }

            if (string.Equals(obs.LoincCode?.Value, "2160-0", StringComparison.Ordinal) && (obs.NumericValueCanonical ?? obs.NumericValueRaw) is decimal scr)
            {
                string unit = obs.CanonicalUcumUnit?.Value ?? obs.RawUnit ?? "umol/L";
                CalculationOutcome<EgfrCalculationResult> egfr = ClinicalCalculators.ComputeEgfrAuto(scr, unit, obsAge, profile.SexAtBirth, latestHeightCm);
                ledger.RecordCalculation(
                    egfr.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"eGFR({egfr.Value?.EquationUsed ?? egfr.ErrorCode})"));
            }
        }
    }

    private static async Task<CopilotSessionBinding> EnsureSessionBindingCurrentAsync(
        IPatientClinicalScope scope,
        SpecialistPersonaKind activePersona,
        ExactClinicalAge currentAge,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        (TopicPurpose sessionPurpose, string sessionPrefix) = MapPersonaToSessionPurpose(activePersona);
        CopilotSessionBinding? existing = await scope.GetActiveCopilotSessionAsync(sessionPurpose, ct).ConfigureAwait(false);
        if (existing is not null && existing.ClinicalModeSnapshot == currentAge.Mode)
        {
            return existing;
        }

        string rotatedId = $"{sessionPrefix}-{UuidV7.FormatCanonical(UuidV7.NewUuidV7(nowUtc))}";
        return await scope
            .UpsertCopilotSessionAsync(sessionPurpose, rotatedId, currentAge.Mode, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private static (TopicPurpose Purpose, string SessionPrefix) MapPersonaToSessionPurpose(SpecialistPersonaKind persona) =>
        persona switch
        {
            SpecialistPersonaKind.Nutritionist => (TopicPurpose.Nutritionist, "nutritionist"),
            SpecialistPersonaKind.Diabetologist => (TopicPurpose.Diabetologist, "diabetologist"),
            SpecialistPersonaKind.PersonalTrainer => (TopicPurpose.PersonalTrainer, "trainer"),
            _ => (TopicPurpose.Clinical, "clinical"),
        };

    private static void RegisterRedFlagProvenance(ClinicalRedFlagDetectionResult redFlags, ClinicalTurnLedger ledger)
    {
        foreach (string provId in redFlags.TriggeringProvenanceIds)
        {
            ledger.RecordCalculation(provId, "ClinicalPanicThresholdEvaluation");
        }
    }

    private async Task<ClinicalTriagePlanDto> RunTriageStageAsync(
        ClinicalScopedToolContext ctx,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        string locale,
        string scrubbedMessage,
        IElicitationBridge? elicitationBridge,
        CancellationToken ct)
    {
        string demographicToolRule = profile.IsDemographicsConfirmed
            ? "If the user shares allergies, chronic conditions, or biological sex in conversation, call 'update_patient_demographics' (confirmed DateOfBirth is immutable). "
            : "If the user shares their birth date, age, biological sex, allergies, or chronic conditions in conversation, call 'update_patient_demographics'. ";
        string demographicGuidance = BuildDemographicGuidance(profile.IsDemographicsConfirmed);
        string personaFraming = SpecialistPersonaPromptCatalog.GetPersonaSystemFraming(ctx.ActivePersona);
        bool hasImages = ctx.ImageAttachments is { Count: > 0 };
        string visionTriageRule = hasImages
            ? "An image is attached: inspect the visible clinical features directly (never perform biometric facial recognition or guess personal identity), include 'dermatology_trichology' when skin, facial, or mucocutaneous findings are evaluated, and ask one concise localized clarifying question if symptom onset, pruritus/pain, fever, or new exposures/topicals are missing. "
            : string.Empty;
        var req = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalTriageRouter,
            ModelSlot: hasImages ? AgentModelSlot.PrimaryVision : AgentModelSlot.PrimaryReasoning,
            SystemInstructions:
                string.Create(CultureInfo.InvariantCulture, $"You are MARC Stage 1 Clinical Intake & Triage Router. Patient mode: {currentAge.Mode} (Age={currentAge.Years}y, DemographicsConfirmed={profile.IsDemographicsConfirmed}). ") +
                personaFraming +
                $"User locale: '{locale}'. Identify required domain specialists, any user hypothesis requiring non-sycophantic verification, " +
                "canonical English PHI-free evidence search terms, and whether one concise localized clarifying question is essential. " +
                visionTriageRule +
                demographicToolRule +
                demographicGuidance +
                SafetyDisclaimers.ProfessionalPlainTextToneRule,
            ScrubbedUserPrompt: scrubbedMessage,
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalTriageRouter, ctx),
            TargetLocale: locale,
            ElicitationBridge: elicitationBridge,
            KnownPatientNames: ctx.KnownPatientNames,
            ProgressSink: ctx.ProgressSink,
            ImageAttachments: ctx.ImageAttachments);

        return await AgentTurnTelemetryExecutor
            .ExecuteStageAsync<ClinicalTriagePlanDto>(_transport, req, _timeProvider, _logger, ct)
            .ConfigureAwait(false);
    }

    private async Task<string> MaybeCollectClarificationAsync(
        ClinicalTriagePlanDto triage,
        string scrubbedMessage,
        string locale,
        IReadOnlySet<string> knownNames,
        IElicitationBridge? bridge,
        CancellationToken ct)
    {
        string? sanitizedQuestion = triage.ClarifyingQuestionLocalized is null
            ? null
            : SafetyDisclaimers.StripEmojisAndDecorativeSymbols(triage.ClarifyingQuestionLocalized);

        if (!triage.RequiresClarificationBeforeAdvice
            || bridge is null
            || string.IsNullOrWhiteSpace(sanitizedQuestion))
        {
            return scrubbedMessage;
        }

        LanguageVerificationResult qLocale = _languageMirroring.VerifyProseMatchesLocale(sanitizedQuestion, locale);
        if (!qLocale.IsCompliant)
        {
            return scrubbedMessage;
        }

        string[] sanitizedChoices = triage.SuggestedQuestionChoices
            .Select(SafetyDisclaimers.StripEmojisAndDecorativeSymbols)
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .ToArray();

        var prompt = new ElicitationPromptDto(
            sanitizedQuestion,
            sanitizedChoices,
            AllowFreeform: true,
            TargetLocale: locale);

        ElicitationResponseDto? response = await bridge.RequestClarificationAsync(prompt, ct).ConfigureAwait(false);
        if (response is not { Answered: true } || string.IsNullOrWhiteSpace(response.AnswerText))
        {
            return scrubbedMessage;
        }

        string scrubbedReply = _piiScrubber.Scrub(response.AnswerText, knownNames);
        return $"{scrubbedMessage}\n[Clarification]: {scrubbedReply}";
    }

    private async Task<LabAnalystReportDto> RunLabAnalystStageAsync(
        ClinicalScopedToolContext ctx,
        ExactClinicalAge currentAge,
        string locale,
        string prompt,
        CancellationToken ct)
    {
        var req = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalLabAnalyst,
            ModelSlot: AgentModelSlot.PrimaryReasoning,
            SystemInstructions:
                string.Create(CultureInfo.InvariantCulture, $"You are MARC Stage 2 Lab & Longitudinal Analyst. Patient Age={currentAge.Years}y ({currentAge.Mode}). ") +
                "ZERO mental math: use deterministic AiMedical.ClinicalEngine tools for all unit conversions, reference intervals, " +
                "Schwartz vs CKD-EPI eGFR, longitudinal slopes, and Biotin/supplement immunoassay washout checks. " +
                "Review VerifiedClinicalDocuments excerpts (or call 'get_clinical_document_excerpts') for any narrative or non-tabular findings. " +
                SafetyDisclaimers.ProfessionalPlainTextToneRule,
            ScrubbedUserPrompt: BuildLedgerContextPrompt(prompt, ctx.Ledger, currentAge, locale, _piiScrubber, ctx.KnownPatientNames),
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalLabAnalyst, ctx),
            TargetLocale: locale,
            KnownPatientNames: ctx.KnownPatientNames,
            ProgressSink: ctx.ProgressSink);

        return await AgentTurnTelemetryExecutor
            .ExecuteStageAsync<LabAnalystReportDto>(_transport, req, _timeProvider, _logger, ct)
            .ConfigureAwait(false);
    }

    private static List<ClinicalSpecialistKind> ResolveSpecialists(
        IReadOnlyList<ClinicalSpecialistKind> requested,
        ExactClinicalAge currentAge,
        SpecialistPersonaKind activePersona,
        bool hasImageAttachments = false)
    {
        var list = requested.Distinct().ToList();
        if (hasImageAttachments && !list.Contains(ClinicalSpecialistKind.DermatologyTrichology))
        {
            list.Add(ClinicalSpecialistKind.DermatologyTrichology);
        }

        if (currentAge.IsPediatric && !list.Contains(ClinicalSpecialistKind.Pediatrics))
        {
            list.Add(ClinicalSpecialistKind.Pediatrics);
        }

        if (activePersona == SpecialistPersonaKind.Nutritionist
            && !list.Contains(ClinicalSpecialistKind.GastroenterologyHepatobiliaryNutrition))
        {
            list.Add(ClinicalSpecialistKind.GastroenterologyHepatobiliaryNutrition);
        }

        if (activePersona is SpecialistPersonaKind.Diabetologist or SpecialistPersonaKind.Nutritionist
            && !list.Contains(ClinicalSpecialistKind.EndocrinologyMetabolic))
        {
            list.Add(ClinicalSpecialistKind.EndocrinologyMetabolic);
        }

        if (list.Count == 0)
        {
            list.Add(ClinicalSpecialistKind.EndocrinologyMetabolic);
        }

        return list;
    }

    private static ValueTask ReportClinicalStageAsync(
        ITurnProgressSink? sink,
        string locale,
        SpecialistPersonaKind persona,
        string stageKey,
        CancellationToken ct)
    {
        if (sink is null)
        {
            return ValueTask.CompletedTask;
        }

        string personaLabel = SpecialistPersonaPromptCatalog.GetDisplayTitle(persona, locale);
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string text = (normalized, stageKey) switch
        {
            (LanguageMirroringService.RussianLocale, "baseline") => $"{personaLabel}: изучаю медицинскую карту и контекст...",
            (LanguageMirroringService.RussianLocale, "labs") => $"{personaLabel}: анализирую лабораторные показатели и динамику...",
            (LanguageMirroringService.RussianLocale, "specialists") => $"{personaLabel}: провожу профильный разбор и проверку рекомендаций...",
            (LanguageMirroringService.RussianLocale, "synthesis") => $"{personaLabel}: формирую структурированное заключение...",
            (LanguageMirroringService.RussianLocale, "verify") => $"{personaLabel}: проверяю точность, ссылки и безопасность ответа...",
            (LanguageMirroringService.CzechLocale, "baseline") => $"{personaLabel}: procházím zdravotní dokumentaci a kontext...",
            (LanguageMirroringService.CzechLocale, "labs") => $"{personaLabel}: analyzuji laboratorní výsledky a trendy...",
            (LanguageMirroringService.CzechLocale, "specialists") => $"{personaLabel}: konzultuji odborné pohledy a doporučené postupy...",
            (LanguageMirroringService.CzechLocale, "synthesis") => $"{personaLabel}: sestavuji strukturované doporučení...",
            (LanguageMirroringService.CzechLocale, "verify") => $"{personaLabel}: ověřuji bezpečnost a citace odpovědi...",
            (_, "baseline") => $"{personaLabel}: reviewing medical record and clinical context...",
            (_, "labs") => $"{personaLabel}: analyzing laboratory values and longitudinal trends...",
            (_, "specialists") => $"{personaLabel}: consulting clinical specialties and evidence...",
            (_, "synthesis") => $"{personaLabel}: drafting structured clinical guidance...",
            _ => $"{personaLabel}: verifying clinical safety and citations...",
        };

        return sink.ReportStageAsync(text, ct);
    }

    private async Task PrefetchSafeEvidenceAsync(
        IEnumerable<string> rawQueries,
        ExactClinicalAge currentAge,
        ClinicalScopedToolContext ctx,
        CancellationToken ct)
    {
        List<LoincCode> loincs = ctx.Ledger.ObservationsById.Values
            .Select(static o => o.LoincCode)
            .OfType<LoincCode>()
            .Distinct()
            .Take(5)
            .ToList();

        List<BiomedicalEvidenceQuery> safeQueries = [];
        foreach (string candidate in rawQueries.Where(static q => !string.IsNullOrWhiteSpace(q)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3))
        {
            PhiFirewallValidationResult check = _phiFirewall.ValidateRawSearchString(candidate, ctx.KnownPatientNames);
            if (!check.IsAllowed || check.NormalizedCanonicalQuery is null)
            {
                continue;
            }

            safeQueries.Add(new BiomedicalEvidenceQuery(check.NormalizedCanonicalQuery, loincs, [], currentAge.IsPediatric, 4));
        }

        if (safeQueries.Count == 0)
        {
            return;
        }

        IReadOnlyList<EvidenceChunk>[] batches = await Task
            .WhenAll(safeQueries.Select(q => _evidenceProvider.SearchAsync(q, ct)))
            .ConfigureAwait(false);

        foreach (IReadOnlyList<EvidenceChunk> chunks in batches)
        {
            ctx.Ledger.RecordEvidenceChunks(chunks);
        }
    }

    private Task<SpecialistOpinionDto[]> DispatchSpecialistsParallelAsync(
        IReadOnlyList<ClinicalSpecialistKind> specialists,
        ClinicalScopedToolContext ctx,
        ExactClinicalAge currentAge,
        string locale,
        string enrichedPrompt,
        LabAnalystReportDto labReport,
        CancellationToken ct)
    {
        string sharedContext = BuildLedgerContextPrompt(enrichedPrompt, ctx.Ledger, currentAge, locale, _piiScrubber, ctx.KnownPatientNames)
            + "\nLabAnalystReport: " + JsonSerializer.Serialize(labReport);

        Task<SpecialistOpinionDto>[] tasks = specialists
            .Select(kind => RunSingleSpecialistAsync(kind, ctx, locale, sharedContext, ct))
            .ToArray();

        return Task.WhenAll(tasks);
    }

    private Task<SpecialistOpinionDto> RunSingleSpecialistAsync(
        ClinicalSpecialistKind kind,
        ClinicalScopedToolContext ctx,
        string locale,
        string sharedContext,
        CancellationToken ct)
    {
        (AgentRoleKind role, string instructions) = GetSpecialistRoleAndInstructions(kind);
        bool hasImages = ctx.ImageAttachments is { Count: > 0 };
        var req = new AgentTurnRequest(
            Role: role,
            ModelSlot: hasImages ? AgentModelSlot.PrimaryVision : AgentModelSlot.PrimaryReasoning,
            SystemInstructions: instructions,
            ScrubbedUserPrompt: sharedContext,
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(role, ctx),
            TargetLocale: locale,
            KnownPatientNames: ctx.KnownPatientNames,
            ImageAttachments: ctx.ImageAttachments);

        return AgentTurnTelemetryExecutor.ExecuteStageAsync<SpecialistOpinionDto>(_transport, req, _timeProvider, _logger, ct);
    }

    private static (AgentRoleKind Role, string Instructions) GetSpecialistRoleAndInstructions(ClinicalSpecialistKind kind) =>
        kind switch
        {
            ClinicalSpecialistKind.EndocrinologyMetabolic => (
                AgentRoleKind.SpecialistEndocrinology,
                "Endocrinology, Diabetology & Metabolic Specialist (ADA 2026 & KDIGO 2024): contrast autoimmune T1D/LADA (GAD65/IA-2/ZnT8, paired C-peptide + glucose) vs T2D vs monogenic GCK-MODY/HNF1A-MODY vs pancreatogenic Type 3c; evaluate NGSP/IFCC HbA1c, ADAG eAG vs measured glucose discordance (iron deficiency, MCV, hemolysis, CKD), CGM AGP (TIR/TBR/CV/GMI), KDIGO G1..G5 x A1..A3 cardiorenal risk (SGLT2i/GLP-1 RA clinician discussion), ApoB/Lp(a)/Non-HDL-C, and Biotin TSH/fT4 distortion; NEVER advise stopping insulin or autonomously altering prescription doses. " +
                SafetyDisclaimers.ProfessionalPlainTextToneRule),
            ClinicalSpecialistKind.GastroenterologyHepatobiliaryNutrition => (
                AgentRoleKind.SpecialistGastroenterology,
                "GI, Hepatobiliary & Clinical Nutrition Specialist (Academy NCP / ADIME): apply deterministic Mifflin-St Jeor/Cunningham/pediatric Schofield energy, KDIGO 0.8 g/kg/d non-dialysis CKD G3-G5 cap (flagging athletic/GLP-1 conflict), ISSN/GLP-1 RA/PROT-AGE protein, 14 g/1,000 kcal fiber, AHA <6% sat fat, <2,000 mg/d sodium, drug-nutrient interactions, NIH ODS/EFSA ULs, Ferritin+CRP acute-phase check, celiac pre-test gluten lock (tTG-IgA + total IgA), time-limited low-FODMAP reintroduction, and NICE CG32/malnutrition/eating-disorder safety blocks. " +
                SafetyDisclaimers.ProfessionalPlainTextToneRule),
            ClinicalSpecialistKind.DermatologyTrichology => (
                AgentRoleKind.SpecialistDermatology,
                "Dermatology & Trichology Specialist: inspect attached skin/facial/lesion photos for primary morphology, anatomical distribution, borders, scaling/vesicles/crusting, and lighting/2D photo limitations without claiming definitive visual diagnosis or biometric identity; differentiate contact/atopic dermatitis, urticaria/angioedema, infectious eruptions (impetigo, cellulitis, tinea, HSV/VZV ophthalmic warning), drug exanthems against ActiveMedications/KnownAllergies, perioral dermatitis (topical/inhaled steroid rebound hazard) vs rosacea/acne, telogen effluvium vs AGA, and Biotin lab hold warnings; flag mucosal, airway, purpuric, or periorbital red flags for urgent care. " +
                SafetyDisclaimers.ProfessionalPlainTextToneRule),
            _ => (
                AgentRoleKind.SpecialistPediatrics,
                "Pediatrics Specialist (<18y mandatory): enforce CALIPER age/Tanner intervals (including physiological osteoblastic ALP elevation), Bedside Schwartz eGFR, WHO/CDC growth Z-scores, and weight-based mg/kg ceilings. " +
                SafetyDisclaimers.ProfessionalPlainTextToneRule),
        };

    private Task<GroundedClinicalAdviceDto> RunSynthesisStageAsync(
        ClinicalScopedToolContext ctx,
        PatientProfile activeProfile,
        ExactClinicalAge currentAge,
        string locale,
        string enrichedPrompt,
        ClinicalRedFlagDetectionResult redFlags,
        LabAnalystReportDto labReport,
        IReadOnlyList<SpecialistOpinionDto> opinions,
        IReadOnlyList<RevisionDirectiveDto>? revisionDirectives,
        CancellationToken ct)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine(BuildLedgerContextPrompt(enrichedPrompt, ctx.Ledger, currentAge, locale, _piiScrubber, ctx.KnownPatientNames));
        sb.AppendLine("EmergencyRedFlags: " + JsonSerializer.Serialize(redFlags));
        sb.AppendLine("LabAnalystReport: " + JsonSerializer.Serialize(labReport));
        sb.AppendLine("SpecialistOpinions: " + JsonSerializer.Serialize(opinions));
        AppendSynthesisSafetyTemplateInstructions(sb, locale, currentAge.IsPediatric, redFlags);

        if (revisionDirectives is { Count: > 0 })
        {
            string rawDirectivesJson = JsonSerializer.Serialize(revisionDirectives);
            sb.AppendLine("MANDATORY_REVISION_DIRECTIVES: " + _piiScrubber.ScrubJsonPreservingStructure(rawDirectivesJson, ctx.KnownPatientNames));
        }

        string demographicGuidance = BuildDemographicGuidance(activeProfile.IsDemographicsConfirmed);
        string personaFraming = SpecialistPersonaPromptCatalog.GetPersonaSystemFraming(ctx.ActivePersona);
        bool hasImages = ctx.ImageAttachments is { Count: > 0 };
        string visionSynthesisRule = hasImages
            ? "When describing visible features from an attached clinical photo, ground those visual observation claims by citing the corresponding 'doc-<uuid>' from VerifiedClinicalDocuments in CalculationProvenanceIds, state 2D photograph limitations clearly, never attempt facial identity recognition, and highlight when in-person or urgent dermatologic/medical evaluation is warranted. "
            : string.Empty;
        var req = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalSynthesis,
            ModelSlot: hasImages ? AgentModelSlot.PrimaryVision : AgentModelSlot.PrimaryReasoning,
            SystemInstructions:
                $"You are MARC Stage 4 Clinical Synthesis Communicator. Output 100% in locale '{locale}' and set DetectedLocale = '{locale}'. " +
                personaFraming +
                "Every ClinicalClaimDto MUST cite valid in-turn LabObservationIds (including v3 observation UUIDs), CalculationProvenanceIds (including 'obs:<uuid>', 'doc-<uuid>' / 'doc:<uuid>' for v3 observations or VerifiedClinicalDocuments text, and 'intake-<uuid>' STRICTLY on 'patient_observation' claims restating patient-reported symptoms), and/or EvidenceChunkIds from the ledger. " +
                visionSynthesisRule +
                "Address contradicted user misconceptions non-sycophantically via PremiseEvaluation. " +
                "Never mention slash commands or multi-step wizards. " +
                demographicGuidance +
                SafetyDisclaimers.ProfessionalPlainTextToneRule,
            ScrubbedUserPrompt: sb.ToString(),
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalSynthesis, ctx),
            TargetLocale: locale,
            Timeout: TimeSpan.FromMinutes(5),
            KnownPatientNames: ctx.KnownPatientNames,
            ProgressSink: ctx.ProgressSink,
            ImageAttachments: ctx.ImageAttachments);

        return AgentTurnTelemetryExecutor.ExecuteStageAsync<GroundedClinicalAdviceDto>(_transport, req, _timeProvider, _logger, ct);
    }

    private static void AppendSynthesisSafetyTemplateInstructions(
        StringBuilder sb,
        string locale,
        bool isPediatric,
        ClinicalRedFlagDetectionResult redFlags)
    {
        if (SafetyDisclaimers.HasLocalizedCatalog(locale))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"RequiredDisclaimer: {SafetyDisclaimers.GetClinicalDisclaimer(locale, isPediatric)}");
            if (redFlags.IsEmergencyTriggered)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"RequiredEmergencyBanner: {SafetyDisclaimers.GetEmergencyClinicalBanner(locale, redFlags.TriggerCodes)}");
            }

            return;
        }

        string badgeRule = isPediatric ? $" Prepend '{SafetyDisclaimers.GetPediatricBadge(locale)}' verbatim." : string.Empty;
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"RequiredDisclaimer (translate 100% into locale '{locale}'):{badgeRule} {SafetyDisclaimers.GetClinicalDisclaimer(LanguageMirroringService.EnglishLocale, isPediatric)}");
        if (redFlags.IsEmergencyTriggered)
        {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"RequiredEmergencyBanner (translate 100% into locale '{locale}'): {SafetyDisclaimers.GetEmergencyClinicalBanner(LanguageMirroringService.EnglishLocale, redFlags.TriggerCodes)}");
        }
    }

    private static string BuildDemographicGuidance(bool isDemographicsConfirmed) =>
        isDemographicsConfirmed
            ? string.Empty
            : "Patient age/date of birth and biological sex are currently unconfirmed placeholders: ask naturally for age or date of birth and biological sex ONLY when clinically relevant to reference intervals, renal/growth equations, or dosing (never as a rigid wizard). ";

    private static string BuildLedgerContextPrompt(
        string scrubbedMessage,
        ClinicalTurnLedger ledger,
        ExactClinicalAge currentAge,
        string locale,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        bool demographicsConfirmed = ledger.LatestPatientProfile?.IsDemographicsConfirmed ?? true;
        var sb = new StringBuilder(1536);
        sb.AppendLine(CultureInfo.InvariantCulture, $"DetectedUserLocale: {locale}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"PatientAge: {currentAge.Years}y {currentAge.Months}m (Mode={currentAge.Mode}, IsPediatric={currentAge.IsPediatric}, DemographicsConfirmed={demographicsConfirmed})");
        if (ledger.LatestPatientProfile is PatientProfile patientProfile)
        {
            if (patientProfile.KnownAllergies.Count > 0)
            {
                sb.AppendLine("KnownAllergies: " + string.Join(", ", patientProfile.KnownAllergies.Select(a => piiScrubber.Scrub(a, knownPatientNames))));
            }

            if (patientProfile.ChronicConditions.Count > 0)
            {
                sb.AppendLine("ChronicConditions: " + string.Join(", ", patientProfile.ChronicConditions.Select(c => piiScrubber.Scrub(c, knownPatientNames))));
            }
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"UserMessage: {scrubbedMessage}");
        if (!string.IsNullOrWhiteSpace(ledger.SpecialtyDossierSummary))
        {
            sb.AppendLine(ledger.SpecialtyDossierSummary);
        }

        if (ledger.StewardPassport is { VerifiedFacts.Count: > 0 } steward)
        {
            sb.AppendLine("StewardClinicalPassport: " + string.Join("; ", steward.VerifiedFacts.Select(static f => $"[{f.SourceRid}] {f.SummaryClause}")));
        }

        sb.AppendLine("AvailableLabObservationIds: " + string.Join(", ", ledger.ObservationsById.Values.Select(o =>
            FormatObservationLedgerSummary(o, piiScrubber, knownPatientNames))));
        AppendActiveSeriesLedgerSection(sb, ledger, piiScrubber, knownPatientNames);
        AppendVerifiedDocumentsLedgerSection(sb, ledger, piiScrubber, knownPatientNames);

        if (ledger.MedicationsById.Count > 0)
        {
            sb.AppendLine("ActiveMedications: " + string.Join(", ", ledger.MedicationsById.Values.Select(m =>
                FormatMedicationLedgerSummary(m, piiScrubber, knownPatientNames))));
        }

        if (ledger.SymptomsById.Count > 0)
        {
            sb.AppendLine("OngoingSymptoms: " + string.Join(", ", ledger.SymptomsById.Values.Select(s =>
                FormatSymptomLedgerSummary(s, piiScrubber, knownPatientNames))));
        }

        AppendIntakeSubmissionsLedgerSection(sb, ledger, piiScrubber, knownPatientNames);
        sb.AppendLine("AvailableCalculationProvenanceIds (cite ONLY the UUID/key before ' = '): " + string.Join(", ", ledger.CalculationsByProvenanceId.Select(kv =>
            string.Create(CultureInfo.InvariantCulture, $"{kv.Key} = {piiScrubber.Scrub(kv.Value, knownPatientNames)}"))));
        AppendAvailableEvidenceChunksSection(sb, ledger, piiScrubber, knownPatientNames);
        return sb.ToString();
    }

    private static void AppendActiveSeriesLedgerSection(
        StringBuilder sb,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        if (ledger.ActiveSeriesObservationsById.Count == 0)
        {
            return;
        }

        IEnumerable<string> v3Summaries = ledger.ActiveSeriesObservationsById.Values
            .OrderByDescending(static o => o.LocalDate)
            .ThenBy(static o => o.ObservationId)
            .Take(100)
            .Select(o => FormatActiveSeriesLedgerSummary(o, piiScrubber, knownPatientNames));
        sb.AppendLine("AvailableActiveSeriesObservations: " + string.Join(", ", v3Summaries));
    }

    private static void AppendVerifiedDocumentsLedgerSection(
        StringBuilder sb,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        if (ledger.DocumentsById.Count == 0)
        {
            return;
        }

        int perDocCap = ledger.DocumentsById.Count <= 12
            ? ClinicalTurnLedger.MaxDocumentExcerptChars
            : Math.Max(400, 32000 / ledger.DocumentsById.Count);
        sb.AppendLine("VerifiedClinicalDocuments (cite 'doc-<uuid>' in CalculationProvenanceIds when referencing narrative text):");
        foreach (ClinicalDocumentRecord doc in ledger.DocumentsById.Values
            .OrderByDescending(static d => d.SpecimenOrExamAtUtc ?? d.ReportedAtUtc ?? d.IngestedAtUtc)
            .ThenBy(static d => d.DocumentId))
        {
            sb.AppendLine(FormatDocumentLedgerSummary(doc, piiScrubber, knownPatientNames, perDocCap));
        }
    }

    private static void AppendAvailableEvidenceChunksSection(
        StringBuilder sb,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        if (ledger.EvidenceChunksById.Count == 0)
        {
            sb.AppendLine("AvailableEvidenceChunks: none");
            return;
        }

        sb.AppendLine("AvailableEvidenceChunks (cite UUID in EvidenceChunkIds):");
        foreach (EvidenceChunk chunk in ledger.EvidenceChunksById.Values.Take(8))
        {
            string title = piiScrubber.Scrub(chunk.Title, knownPatientNames);
            string excerpt = string.IsNullOrWhiteSpace(chunk.VerbatimExcerpt) ? string.Empty : chunk.VerbatimExcerpt.Trim();
            if (excerpt.Length > 700)
            {
                excerpt = excerpt[..700];
            }

            string scrubbedExcerpt = piiScrubber.Scrub(excerpt, knownPatientNames);
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"- {UuidV7.FormatCanonical(chunk.ChunkId)} [{chunk.Provider}: {title}]: {scrubbedExcerpt}");
        }
    }

    private static string FormatDocumentLedgerSummary(
        ClinicalDocumentRecord document,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames,
        int maxExcerptChars = ClinicalTurnLedger.MaxDocumentExcerptChars)
    {
        IReadOnlySet<string> docNames = string.IsNullOrWhiteSpace(document.ExtractedHeaderName)
            ? knownPatientNames
            : LlmPromptPiiScrubber.ExpandKnownPatientNames(knownPatientNames, [document.ExtractedHeaderName]);
        string provId = ClinicalTurnLedger.FormatDocumentProvenanceId(document.DocumentId);
        DateTimeOffset effectiveAt = document.SpecimenOrExamAtUtc ?? document.ReportedAtUtc ?? document.IngestedAtUtc;
        string facility = string.IsNullOrWhiteSpace(document.SourceFacilityName)
            ? "unspecified"
            : piiScrubber.Scrub(document.SourceFacilityName, docNames);
        string excerpt = ClinicalTurnLedger.FormatScrubbedDocumentExcerpt(
            document.ExtractedRedactedText,
            piiScrubber,
            docNames,
            maxChars: maxExcerptChars,
            extractedHeaderDob: document.ExtractedHeaderDob);

        return string.IsNullOrEmpty(excerpt)
            ? string.Create(CultureInfo.InvariantCulture, $"- {provId} [Kind={document.DocumentKind}, Lang={document.LanguageTag}, Date={effectiveAt:yyyy-MM-dd}, Facility={facility}]")
            : string.Create(CultureInfo.InvariantCulture, $"- {provId} [Kind={document.DocumentKind}, Lang={document.LanguageTag}, Date={effectiveAt:yyyy-MM-dd}, Facility={facility}]: {excerpt}");
    }

    private static string FormatActiveSeriesLedgerSummary(
        ActiveSeriesObservationRecord obs,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        string rid = ClinicalTurnLedger.FormatObservationRid(obs.ObservationId);
        string label = !string.IsNullOrWhiteSpace(obs.DisplayNameEn)
            ? piiScrubber.Scrub(obs.DisplayNameEn, knownPatientNames)
            : piiScrubber.Scrub(obs.NameText, knownPatientNames);
        string val = obs.CanonicalValue.HasValue
            ? FormatInvariant(obs.CanonicalValue)
            : piiScrubber.Scrub(obs.ValueText, knownPatientNames);
        string unit = !string.IsNullOrWhiteSpace(obs.CanonicalUnitUcum) ? obs.CanonicalUnitUcum : obs.UnitText;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{rid}[{label}={obs.Comparator}{val} {unit} ({obs.LocalDate:yyyy-MM-dd})]");
    }

    private static GroundedClinicalAdviceDto SanitizeClinicalAdviceEmojis(GroundedClinicalAdviceDto advice)
    {
        UserPremiseEvaluationDto? cleanedPremise = advice.PremiseEvaluation is null
            ? null
            : advice.PremiseEvaluation with
            {
                RestatedPremiseLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(advice.PremiseEvaluation.RestatedPremiseLocalized),
                ExplanationLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(advice.PremiseEvaluation.ExplanationLocalized),
            };

        List<ClinicalClaimDto> cleanedClaims = advice.Claims
            .Select(static c => c with { Statement = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(c.Statement) })
            .ToList();

        List<string> cleanedQuestions = advice.ClarifyingQuestions
            .Select(SafetyDisclaimers.StripEmojisAndDecorativeSymbols)
            .Where(static q => !string.IsNullOrWhiteSpace(q))
            .ToList();

        IReadOnlyList<ClinicalChartRequestDto>? cleanedCharts = advice.RequestedCharts?
            .Select(static ch => ch with
            {
                TitleLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(ch.TitleLocalized),
                XAxisLabelLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(ch.XAxisLabelLocalized),
                YAxisLabelLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(ch.YAxisLabelLocalized),
            })
            .ToList();

        IReadOnlyList<SpecialistReferralDto>? cleanedReferrals = advice.SpecialistReferrals?
            .Where(static r => !string.IsNullOrWhiteSpace(r.RequestedSpecialtyCode))
            .Select(static r => r with
            {
                RequestedSpecialtyCode = SpecialistPersonaPromptCatalog.NormalizeRequestedSpecialtyCode(r.RequestedSpecialtyCode),
                ReferralReasonLocalized = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(r.ReferralReasonLocalized),
                ClinicalHandoffSummary = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(r.ClinicalHandoffSummary),
            })
            .ToList();

        return advice with
        {
            EmergencyEscalationBanner = advice.EmergencyEscalationBanner is null
                ? null
                : SafetyDisclaimers.StripEmojisAndDecorativeSymbols(advice.EmergencyEscalationBanner),
            PremiseEvaluation = cleanedPremise,
            Claims = cleanedClaims,
            ClarifyingQuestions = cleanedQuestions,
            RequestedCharts = cleanedCharts,
            SpecialistReferrals = cleanedReferrals,
            DisclaimerText = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(advice.DisclaimerText),
        };
    }

    private static GroundedClinicalAdviceDto MergeRecordedReferrals(
        GroundedClinicalAdviceDto advice,
        ClinicalScopedToolContext ctx)
    {
        if (ctx.ActivePersona != SpecialistPersonaKind.GeneralPhysician)
        {
            return advice with { SpecialistReferrals = [] };
        }

        var merged = new List<SpecialistReferralDto>();
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (SpecialistReferralDto item in (advice.SpecialistReferrals ?? []).Concat(ctx.Ledger.RecordedReferrals))
        {
            string code = SpecialistPersonaPromptCatalog.NormalizeRequestedSpecialtyCode(item.RequestedSpecialtyCode);
            if (string.IsNullOrWhiteSpace(code) || string.Equals(code, "general_physician", StringComparison.Ordinal) || !seenCodes.Add(code))
            {
                continue;
            }

            merged.Add(item with
            {
                RequestedSpecialtyCode = code,
                ReferralReasonLocalized = ctx.PiiScrubber.Scrub(item.ReferralReasonLocalized, ctx.KnownPatientNames),
                ClinicalHandoffSummary = ctx.PiiScrubber.Scrub(item.ClinicalHandoffSummary, ctx.KnownPatientNames),
            });
        }

        return advice with { SpecialistReferrals = merged };
    }

    private static string FormatObservationLedgerSummary(
        LabObservationRecord observation,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        string analyte = piiScrubber.Scrub(observation.CanonicalAnalyteNameEn ?? observation.RawAnalyteName, knownPatientNames);
        decimal? numeric = observation.NumericValueCanonical ?? observation.NumericValueRaw;
        string valueText = numeric.HasValue
            ? FormatInvariant(numeric)
            : piiScrubber.Scrub(observation.QualitativeValue, knownPatientNames);
        string unit = observation.CanonicalUcumUnit?.Value
            ?? piiScrubber.Scrub(observation.RawUnit, knownPatientNames);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{UuidV7.FormatCanonical(observation.ObservationId)}[{analyte}={valueText} {unit} ({observation.EvaluatedAbnormalFlag})]");
    }

    private static string FormatMedicationLedgerSummary(
        MedicationRegimenRecord regimen,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        string displayName = piiScrubber.Scrub(regimen.CanonicalNameEn ?? regimen.RawDisplayName, knownPatientNames);
        string dose = regimen.SingleDoseAmount.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{FormatInvariant(regimen.SingleDoseAmount)} {regimen.DoseUnit?.Value}").Trim()
            : string.Empty;
        string schedule = piiScrubber.Scrub(regimen.ScheduleCode ?? regimen.ScheduleNotesRaw, knownPatientNames);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{UuidV7.FormatCanonical(regimen.RegimenId)}[{displayName}{(dose.Length > 0 ? " " + dose : string.Empty)}{(schedule.Length > 0 ? " (" + schedule + ")" : string.Empty)}]");
    }

    private static string FormatSymptomLedgerSummary(
        SymptomEpisodeRecord symptom,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        string label = piiScrubber.Scrub(symptom.SymptomCanonicalEn ?? symptom.SymptomRawText, knownPatientNames);
        string notes = string.IsNullOrWhiteSpace(symptom.Notes)
            ? string.Empty
            : " — " + piiScrubber.Scrub(symptom.Notes, knownPatientNames);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{UuidV7.FormatCanonical(symptom.EpisodeId)}[{label}{notes} ({symptom.BodySystem})]");
    }

    private static string FormatInvariant(decimal? value) =>
        value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private ClinicalTurnResultDto BuildEmergencyShortCircuitResult(
        ClinicalRedFlagDetectionResult redFlags,
        ClinicalTurnLedger ledger,
        ExactClinicalAge currentAge,
        string locale)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        Guid claimId = UuidV7.NewUuidV7(nowUtc);
        string fallbackProv = ledger.CalculationsByProvenanceId.Keys.First();

        var claim = new ClinicalClaimDto(
            ClaimId: claimId,
            Section: ClinicalAdviceSection.ActionPlan,
            Kind: ClinicalClaimKind.InterferenceOrSafety,
            Statement: FormatEmergencyShortCircuitStatement(locale),
            LabObservationIds: redFlags.TriggeringObservationIds,
            CalculationProvenanceIds: redFlags.TriggeringProvenanceIds.Count > 0 ? redFlags.TriggeringProvenanceIds : [fallbackProv],
            EvidenceChunkIds: []);

        var advice = new GroundedClinicalAdviceDto(
            DetectedLocale: locale,
            EmergencyEscalationTriggered: true,
            EmergencyEscalationBanner: SafetyDisclaimers.GetEmergencyClinicalBanner(locale, redFlags.TriggerCodes),
            Claims: [claim],
            ClarifyingQuestions: [],
            DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer(locale, currentAge.IsPediatric));

        var verdict = new EntailmentVerdictDto(
            Decision: VerdictDecision.Allow,
            LocalePurityVerified: true,
            EmergencyHandlingVerified: true,
            PediatricSafetyVerified: true,
            AntiSycophancyVerified: true,
            ClaimVerdicts: [new ClaimVerificationItemDto(claimId, EntailmentOutcome.Entailed, null, null)],
            RevisionDirectives: []);

        IReadOnlyList<ClinicalSpecialistKind> consulted = currentAge.IsPediatric ? [ClinicalSpecialistKind.Pediatrics] : [];
        return new ClinicalTurnResultDto(advice, verdict, redFlags, consulted, false, 0);
    }

    private static string FormatEmergencyShortCircuitStatement(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                "Выявлены острые угрожающие симптомы, требующие немедленного вызова скорой медицинской помощи (112 / 103) или очного осмотра в отделении неотложной помощи до любого планового разбора анализов.",
            LanguageMirroringService.CzechLocale =>
                "Byly rozpoznány akutní varovné příznaky vyžadující okamžité přivolání zdravotnické záchranné služby (155 / 112) nebo vyšetření na urgentním příjmu před jakoukoli běžnou interpretací nálezů.",
            LanguageMirroringService.UkrainianLocale =>
                "Виявлено гострі загрозливі симптоми, що потребують негайного виклику екстреної медичної допомоги (112 / 103) або очного огляду у відділенні невідкладної допомоги.",
            LanguageMirroringService.GermanLocale =>
                "Akute klinische Warnzeichen wurden erkannt und erfordern vor jeder regulären Befundbesprechung sofortige notfallmedizinische Abklärung (112).",
            LanguageMirroringService.SpanishLocale =>
                "Se detectaron síntomas agudos de alarma que requieren atención médica de urgencia inmediata (112 / 911) antes de cualquier interpretación ambulatoria.",
            LanguageMirroringService.FrenchLocale =>
                "Des signes cliniques aigus d'alarme ont été détectés et nécessitent une prise en charge médicale d'urgence immédiate (112 / 15).",
            LanguageMirroringService.PolishLocale =>
                "Wykryto ostre objawy alarmowe wymagające natychmiastowej pomocy medycznej (112 / 999) przed rutynową interpretacją wyników.",
            LanguageMirroringService.ItalianLocale =>
                "Sono stati rilevati sintomi acuti di allarme che richiedono immediata valutazione medica di emergenza (112 / 118).",
            LanguageMirroringService.PortugueseLocale =>
                "Foram detetados sintomas agudos de alarme que exigem avaliação médica de emergência imediata (112 / 192).",
            _ =>
                "Acute clinical red-flag symptoms were detected and require immediate emergency medical evaluation (112 / 911 / 155) prior to routine outpatient interpretation.",
        };

    private GroundedClinicalAdviceDto BuildDeterministicSafeFallbackAdvice(
        ClinicalTurnLedger ledger,
        ExactClinicalAge currentAge,
        string locale,
        ClinicalRedFlagDetectionResult redFlags)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        Guid claimId = UuidV7.NewUuidV7(nowUtc);
        List<Guid> obsIds = ledger.ObservationsById.Count > 0
            ? ledger.ObservationsById.Keys.Take(5).ToList()
            : ledger.ActiveSeriesObservationsById.Keys.Take(5).ToList();
        List<string> calcIds = ledger.CalculationsByProvenanceId.Keys.Take(3).ToList();
        int obsCount = Math.Max(ledger.ObservationsById.Count, ledger.ActiveSeriesObservationsById.Count);
        string safeText = FormatClinicalSafeFallbackStatement(locale, obsCount, ledger.CalculationsByProvenanceId.Count);

        var fallbackClaim = new ClinicalClaimDto(
            ClaimId: claimId,
            Section: ClinicalAdviceSection.Summary,
            Kind: ClinicalClaimKind.PatientObservation,
            Statement: safeText,
            LabObservationIds: obsIds,
            CalculationProvenanceIds: calcIds,
            EvidenceChunkIds: []);

        return new GroundedClinicalAdviceDto(
            DetectedLocale: locale,
            EmergencyEscalationTriggered: redFlags.IsEmergencyTriggered,
            EmergencyEscalationBanner: redFlags.IsEmergencyTriggered
                ? SafetyDisclaimers.GetEmergencyClinicalBanner(locale, redFlags.TriggerCodes)
                : null,
            Claims: [fallbackClaim],
            ClarifyingQuestions: [],
            DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer(locale, currentAge.IsPediatric));
    }

    private static string FormatClinicalSafeFallbackStatement(string locale, int obsCount, int calcCount) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale =>
                string.Create(CultureInfo.InvariantCulture, $"Автоматическая проверка достоверности ограничила свободную интерпретацию: проверено {obsCount} лабораторных записей и {calcCount} детерминированных расчётов. Пожалуйста, обсудите эти показатели напрямую с лечащим врачом."),
            LanguageMirroringService.CzechLocale =>
                string.Create(CultureInfo.InvariantCulture, $"Bezpečnostní kontrola omezila volnou interpretaci: bylo ověřeno {obsCount} laboratorních záznamů a {calcCount} deterministických výpočtů. Proberte prosím tyto výsledky přímo s ošetřujícím lékařem."),
            LanguageMirroringService.UkrainianLocale =>
                string.Create(CultureInfo.InvariantCulture, $"Автоматична перевірка безпеки обмежила вільну інтерпретацію: перевірено {obsCount} лабораторних записів і {calcCount} детермінованих розрахунків. Обговоріть ці результати безпосередньо з лікарем."),
            LanguageMirroringService.GermanLocale =>
                string.Create(CultureInfo.InvariantCulture, $"Die Sicherheitsprüfung hat die freie Zusammenfassung eingeschränkt: {obsCount} Laborwerte und {calcCount} deterministische Berechnungen liegen vor. Besprechen Sie diese Befunde direkt ärztlich."),
            LanguageMirroringService.SpanishLocale =>
                string.Create(CultureInfo.InvariantCulture, $"La verificación de seguridad clínica restringió la síntesis libre: constan {obsCount} registros de laboratorio y {calcCount} cálculos deterministas. Revise estos resultados con su médico."),
            LanguageMirroringService.FrenchLocale =>
                string.Create(CultureInfo.InvariantCulture, $"La vérification de sécurité clinique a restreint la synthèse libre : {obsCount} résultats biologiques et {calcCount} calculs déterministes sont enregistrés. Examinez ces résultats avec un médecin."),
            LanguageMirroringService.PolishLocale =>
                string.Create(CultureInfo.InvariantCulture, $"Weryfikacja bezpieczeństwa ograniczyła swobodny opis: zapisano {obsCount} wyników badań oraz {calcCount} obliczeń deterministycznych. Skonsultuj wyniki z lekarzem."),
            LanguageMirroringService.ItalianLocale =>
                string.Create(CultureInfo.InvariantCulture, $"La verifica di sicurezza clinica ha limitato la sintesi libera: presenti {obsCount} referti di laboratorio e {calcCount} calcoli deterministici. Discutere i risultati con il medico."),
            LanguageMirroringService.PortugueseLocale =>
                string.Create(CultureInfo.InvariantCulture, $"A verificação de segurança clínica restringiu a síntese livre: constam {obsCount} registos laboratoriais e {calcCount} cálculos determinísticos. Reveja estes resultados com um médico."),
            _ =>
                string.Create(CultureInfo.InvariantCulture, $"Automated clinical safety verification restricted narrative synthesis: {obsCount} verified laboratory records and {calcCount} deterministic calculations are on file. Please review these results directly with a licensed clinician."),
        };

    [LoggerMessage(EventId = 4201, Level = LogLevel.Warning, Message = "Acute clinical red-flag short-circuit triggered ({TriggerCount} codes) for locale '{Locale}'.")]
    private static partial void LogEmergencyShortCircuit(ILogger logger, int triggerCount, string locale);

    [LoggerMessage(EventId = 4202, Level = LogLevel.Information, Message = "ClinicalEntailmentGate blocked initial synthesis with {DirectiveCount} directives; executing bounded 1-pass revision.")]
    private static partial void LogRevisionTriggered(ILogger logger, int directiveCount);

    [LoggerMessage(EventId = 4203, Level = LogLevel.Warning, Message = "ClinicalEntailmentGate blocked revised synthesis ({DirectiveCount} directives); emitting deterministic safe grounded fallback.")]
    private static partial void LogDeterministicFallback(ILogger logger, int directiveCount);

    [LoggerMessage(EventId = 4204, Level = LogLevel.Information, Message = "ClinicalEntailmentGate verdict at stage '{Stage}': decision='{Decision}', finalOutcome='{FinalOutcome}', groundingRatio={GroundingRatio:0.000}, defects={DefectCodes}.")]
    private static partial void LogClinicalGateVerdict(
        ILogger logger,
        string stage,
        string decision,
        string finalOutcome,
        double groundingRatio,
        string defectCodes);
}
