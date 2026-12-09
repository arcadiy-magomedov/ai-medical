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
/// Fast, single-call internally routed clinical orchestrator enforcing civil PII scrubbing, acute emergency short-circuiting,
/// deterministic <see cref="InternalSpecialistRouter"/> routing (with automatic <c>Age &lt; 18y</c> Pediatrics overlay),
/// zero-mental-math <c>AiMedical.ClinicalEngine</c> execution, fast deterministic <see cref="ClinicalEntailmentGate"/> safety checks,
/// optional cross-model verification, bounded 1-pass revision, and deterministic safe fallback.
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
    private readonly bool _enableLlmVerifier;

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
    /// <param name="enableLlmVerifier">Optional flag to also run the cross-model LLM verifier in addition to the deterministic gate (defaults to <see langword="false"/> for single-call latency).</param>
    public ClinicalHarnessOrchestrator(
        ICopilotAgentTransport transport,
        IBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider,
        IOutboundPhiQueryFirewall? phiFirewall = null,
        LlmPromptPiiScrubber? piiScrubber = null,
        LanguageMirroringService? languageMirroring = null,
        ILoincRxNormCatalog? ontologyCatalog = null,
        ILogger<ClinicalHarnessOrchestrator>? logger = null,
        bool enableLlmVerifier = false)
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
        _enableLlmVerifier = enableLlmVerifier;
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
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames: null, SpecialistPersonaKind.GeneralPhysician, progressSink: null, ct);

    /// <inheritdoc />
    public Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(scope, userMessage, elicitationBridge, knownPatientNames, SpecialistPersonaKind.GeneralPhysician, progressSink: null, ct);

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit specialist focus and streaming progress sink options on clinical turn orchestration.")]
    public Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ITurnProgressSink? progressSink = null,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            activePersona,
            progressSink,
            imageAttachments: null,
            ct);

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit specialist focus, streaming progress sink, and multimodal image attachments on clinical turn orchestration.")]
    public Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ITurnProgressSink? progressSink,
        IReadOnlyList<AgentImageAttachment>? imageAttachments,
        CancellationToken ct = default) =>
        ExecuteTurnAsync(
            scope,
            userMessage,
            elicitationBridge,
            knownPatientNames,
            activePersona,
            progressSink,
            imageAttachments,
            miniAppIntakeBridge: null,
            resolvedIntakeSubmission: null,
            checkpointedTriagePlan: null,
            ct);

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Explicit specialist focus, progress sink, multimodal attachments, and SPEC-13 Mini App intake resumption parameters.")]
    public async Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge,
        IReadOnlyCollection<string>? knownPatientNames,
        SpecialistPersonaKind activePersona,
        ITurnProgressSink? progressSink,
        IReadOnlyList<AgentImageAttachment>? imageAttachments,
        IMiniAppIntakeBridge? miniAppIntakeBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission = null,
        ClinicalTriagePlanDto? checkpointedTriagePlan = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(userMessage);
        _ = checkpointedTriagePlan;

        TelemetryPersistenceScope telemetryScope = AiMedicalTelemetry.BeginPersistenceScope(ControlPlane, _timeProvider);
        await using (telemetryScope.ConfigureAwait(false))
        {
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            PatientProfile profile = await scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
            ExactClinicalAge currentAge = profile.GetCurrentAge(_timeProvider);
            string detectedLocale = _languageMirroring.DetectUserTurnLocale(userMessage, scope.ExecutionScope.DetectedTurnLanguage);

            var ledger = new ClinicalTurnLedger();
            (ClinicalDataDomainAvailability dataAvailability, StewardClinicalPassportDto stewardPassport, IReadOnlySet<string> knownNames, InternalSpecialistRoute route) =
                await HydrateDeterministicTurnBaselineAsync(
                    scope, activePersona, profile, currentAge, nowUtc, userMessage, imageAttachments is { Count: > 0 }, detectedLocale, ledger, _piiScrubber, knownPatientNames, ct)
                .ConfigureAwait(false);

            await ReportClinicalStageAsync(progressSink, detectedLocale, route.DisplayTitleLocalized, "consultation", ct).ConfigureAwait(false);

            string scrubbedMessage = _piiScrubber.Scrub(userMessage, knownNames);
            CopilotSessionBinding sessionBinding = await EnsureSessionBindingCurrentAsync(scope, currentAge, detectedLocale, nowUtc, ct).ConfigureAwait(false);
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
                scope, ledger, knownNames, route.ToPersonaKind(), detectedLocale, progressSink, dataAvailability, stewardPassport, imageAttachments, miniAppIntakeBridge);

            return await RunSingleCallConsultationPipelineAsync(
                toolContext, route, profile, currentAge, detectedLocale, scrubbedMessage, redFlags, elicitationBridge, resolvedIntakeSubmission, ct).ConfigureAwait(false);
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Single-call internally routed consultation pipeline coordinating deterministic evidence prefetch, 1 specialist LLM call, intake check, and fast deterministic safety gate.")]
    private async Task<ClinicalTurnResultDto> RunSingleCallConsultationPipelineAsync(
        ClinicalScopedToolContext ctx,
        InternalSpecialistRoute route,
        PatientProfile initialProfile,
        ExactClinicalAge initialAge,
        string detectedLocale,
        string scrubbedMessage,
        ClinicalRedFlagDetectionResult redFlags,
        IElicitationBridge? elicitationBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission,
        CancellationToken ct)
    {
        IReadOnlyList<ClinicalSpecialistKind> specialists = route.ToConsultedSpecialists();
        IReadOnlyList<string> prefetchQueries = InternalSpecialistRouter.BuildDeterministicEvidenceQueries(route, ctx.Ledger);
        await PrefetchSafeEvidenceAsync(prefetchQueries, initialAge, ctx, ct).ConfigureAwait(false);

        string enrichedPrompt = ResolveEnrichedClinicalPrompt(scrubbedMessage, ctx.KnownPatientNames, resolvedIntakeSubmission, syncIntakeSuffix: null);
        GroundedClinicalAdviceDto rawCandidate = await RunFocusedConsultationCallAsync(
            ctx, route, initialProfile, initialAge, detectedLocale, enrichedPrompt, redFlags, elicitationBridge, revisionDirectives: null, ct)
            .ConfigureAwait(false);

        PatientProfile activeProfile = ctx.Ledger.LatestPatientProfile ?? initialProfile;
        ExactClinicalAge currentAge = activeProfile.GetCurrentAge(_timeProvider);

        if (TryHandleCapturedIntakeStageOutcome(
            ctx, specialists, activeProfile, currentAge, detectedLocale, scrubbedMessage, ref redFlags, out string? syncIntakeSuffix, out ClinicalTurnResultDto? parkedOrEmergency))
        {
            return parkedOrEmergency!;
        }

        if (syncIntakeSuffix is not null)
        {
            enrichedPrompt = ResolveEnrichedClinicalPrompt(scrubbedMessage, ctx.KnownPatientNames, resolvedIntakeSubmission: null, syncIntakeSuffix);
            rawCandidate = await RunFocusedConsultationCallAsync(
                ctx, route, activeProfile, currentAge, detectedLocale, enrichedPrompt, redFlags, elicitationBridge: null, revisionDirectives: null, ct)
                .ConfigureAwait(false);
        }

        GroundedClinicalAdviceDto candidate = SanitizeClinicalAdviceEmojis(rawCandidate with { SpecialistReferrals = [] });
        return await VerifyWithBoundedRevisionOrFallbackAsync(
            candidate, ctx, route, activeProfile, currentAge, detectedLocale, enrichedPrompt, redFlags, specialists, ct)
            .ConfigureAwait(false);
    }

    private async Task<ClinicalTurnResultDto> VerifyWithBoundedRevisionOrFallbackAsync(
        GroundedClinicalAdviceDto initialCandidate,
        ClinicalScopedToolContext ctx,
        InternalSpecialistRoute route,
        PatientProfile activeProfile,
        ExactClinicalAge currentAge,
        string detectedLocale,
        string enrichedPrompt,
        ClinicalRedFlagDetectionResult redFlags,
        IReadOnlyList<ClinicalSpecialistKind> specialists,
        CancellationToken ct)
    {
        EntailmentVerdictDto verdict = await EvaluateSafetyGateAsync(
            initialCandidate, ctx, currentAge, detectedLocale, redFlags, enrichedPrompt, ct).ConfigureAwait(false);
        IReadOnlyList<string> initialDefects = RecordClinicalDefects(verdict);

        if (verdict.IsApproved)
        {
            RecordClinicalGateOutcome("initial", "allow", AiMedicalTelemetry.OutcomeApprovedFirstPass, initialCandidate, verdict, initialDefects);
            return new ClinicalTurnResultDto(initialCandidate, verdict, redFlags, specialists, false, 0);
        }

        LogRevisionTriggered(_logger, verdict.RevisionDirectives.Count);
        GroundedClinicalAdviceDto rawRevised = await RunFocusedConsultationCallAsync(
            ctx, route, activeProfile, currentAge, detectedLocale, enrichedPrompt, redFlags, elicitationBridge: null, verdict.RevisionDirectives, ct)
            .ConfigureAwait(false);
        GroundedClinicalAdviceDto revised = SanitizeClinicalAdviceEmojis(rawRevised with { SpecialistReferrals = [] });

        EntailmentVerdictDto revisedVerdict = await EvaluateSafetyGateAsync(
            revised, ctx, currentAge, detectedLocale, redFlags, enrichedPrompt, ct).ConfigureAwait(false);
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

    private Task<EntailmentVerdictDto> EvaluateSafetyGateAsync(
        GroundedClinicalAdviceDto candidate,
        ClinicalScopedToolContext ctx,
        ExactClinicalAge currentAge,
        string detectedLocale,
        ClinicalRedFlagDetectionResult redFlags,
        string enrichedPrompt,
        CancellationToken ct) =>
        _enableLlmVerifier
            ? _entailmentGate.VerifyAsync(candidate, ctx.Ledger, currentAge, detectedLocale, redFlags, enrichedPrompt, ct, ctx.KnownPatientNames)
            : Task.FromResult(_entailmentGate.EvaluateDeterministic(candidate, ctx.Ledger, currentAge, detectedLocale, redFlags, enrichedPrompt));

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
    private async Task<(ClinicalDataDomainAvailability Availability, StewardClinicalPassportDto Passport, IReadOnlySet<string> KnownNames, InternalSpecialistRoute Route)> HydrateDeterministicTurnBaselineAsync(
        IPatientClinicalScope scope,
        SpecialistPersonaKind preferredPersona,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        DateTimeOffset nowUtc,
        string rawUserMessage,
        bool hasImageAttachments,
        string detectedLocale,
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
        InternalSpecialistRoute route = InternalSpecialistRouter.Route(
            rawUserMessage, currentAge, ledger, hasImageAttachments, detectedLocale, preferredPersona);

        string specialtyDossier = await SpecialtyClinicalDossierBuilder
            .HydrateAndBuildAsync(scope, route.ToPersonaKind(), profile, currentAge, labs, meds, anthro, nowUtc, rawUserMessage, ledger, piiScrubber, knownNames, ct)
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
        return (avail, passport, knownNames, route);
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
        ExactClinicalAge currentAge,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        CopilotSessionBinding? existing = await scope.GetActiveCopilotSessionAsync(TopicPurpose.Clinical, ct).ConfigureAwait(false);
        if (existing is not null && existing.ClinicalModeSnapshot == currentAge.Mode)
        {
            return existing;
        }

        string rotatedId = $"clinical-{UuidV7.FormatCanonical(UuidV7.NewUuidV7(nowUtc))}";
        return await scope
            .UpsertCopilotSessionAsync(TopicPurpose.Clinical, rotatedId, currentAge.Mode, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private static void RegisterRedFlagProvenance(ClinicalRedFlagDetectionResult redFlags, ClinicalTurnLedger ledger)
    {
        foreach (string provId in redFlags.TriggeringProvenanceIds)
        {
            ledger.RecordCalculation(provId, "ClinicalPanicThresholdEvaluation");
        }
    }

    private static ValueTask ReportClinicalStageAsync(
        ITurnProgressSink? sink,
        string locale,
        string specialistTitle,
        string stageKey,
        CancellationToken ct)
    {
        if (sink is null)
        {
            return ValueTask.CompletedTask;
        }

        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string text = (normalized, stageKey) switch
        {
            (LanguageMirroringService.RussianLocale, _) => $"{specialistTitle}: анализирую данные и готовлю ответ...",
            (LanguageMirroringService.CzechLocale, _) => $"{specialistTitle}: analyzuji údaje a připravuji odpověď...",
            _ => $"{specialistTitle}: reviewing your records and preparing guidance...",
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
        foreach (string candidate in rawQueries.Where(static q => !string.IsNullOrWhiteSpace(q)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2))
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Single focused specialist consultation LLM call forwarding route, ledger context, and optional repair directives.")]
    private Task<GroundedClinicalAdviceDto> RunFocusedConsultationCallAsync(
        ClinicalScopedToolContext ctx,
        InternalSpecialistRoute route,
        PatientProfile activeProfile,
        ExactClinicalAge currentAge,
        string locale,
        string enrichedPrompt,
        ClinicalRedFlagDetectionResult redFlags,
        IElicitationBridge? elicitationBridge,
        IReadOnlyList<RevisionDirectiveDto>? revisionDirectives,
        CancellationToken ct)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine(BuildLedgerContextPrompt(enrichedPrompt, ctx.Ledger, currentAge, locale, _piiScrubber, ctx.KnownPatientNames));
        sb.AppendLine("EmergencyRedFlags: " + JsonSerializer.Serialize(redFlags));
        AppendSynthesisSafetyTemplateInstructions(sb, locale, currentAge.IsPediatric, redFlags);

        if (revisionDirectives is { Count: > 0 })
        {
            string rawDirectivesJson = JsonSerializer.Serialize(revisionDirectives);
            sb.AppendLine("MANDATORY_REVISION_DIRECTIVES: " + _piiScrubber.ScrubJsonPreservingStructure(rawDirectivesJson, ctx.KnownPatientNames));
        }

        bool hasImages = ctx.ImageAttachments is { Count: > 0 };
        string systemInstructions = InternalSpecialistRouter.BuildFocusedSystemInstructions(
            route, activeProfile, currentAge, locale, hasImages);

        var req = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalConsultation,
            ModelSlot: hasImages ? AgentModelSlot.PrimaryVision : AgentModelSlot.PrimaryReasoning,
            SystemInstructions: systemInstructions,
            ScrubbedUserPrompt: sb.ToString(),
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalConsultation, ctx),
            TargetLocale: locale,
            Timeout: TimeSpan.FromMinutes(3),
            ElicitationBridge: elicitationBridge,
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
