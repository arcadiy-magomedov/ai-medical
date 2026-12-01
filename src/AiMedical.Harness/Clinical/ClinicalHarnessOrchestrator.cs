using System.Globalization;
using System.Text;
using System.Text.Json;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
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
        _entailmentGate = new ClinicalEntailmentGate(_transport, _languageMirroring, _piiScrubber);
        _ontologyCatalog = ontologyCatalog;
        _logger = logger ?? NullLogger<ClinicalHarnessOrchestrator>.Instance;
    }

    /// <inheritdoc />
    public async Task<ClinicalTurnResultDto> ExecuteTurnAsync(
        IPatientClinicalScope scope,
        string userMessage,
        IElicitationBridge? elicitationBridge = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(userMessage);

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        PatientProfile profile = await scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
        ExactClinicalAge currentAge = profile.GetCurrentAge(_timeProvider);
        string detectedLocale = _languageMirroring.DetectUserTurnLocale(userMessage, scope.ExecutionScope.DetectedTurnLanguage);
        IReadOnlySet<string> knownNames = LlmPromptPiiScrubber.ExtractKnownPatientNames(profile);
        string scrubbedMessage = _piiScrubber.Scrub(userMessage, knownNames);

        var ledger = new ClinicalTurnLedger();
        await HydrateDeterministicTurnBaselineAsync(scope, profile, currentAge, nowUtc, ledger, _piiScrubber, knownNames, ct).ConfigureAwait(false);
        await EnsureSessionBindingCurrentAsync(scope, currentAge, detectedLocale, nowUtc, ct).ConfigureAwait(false);

        ClinicalRedFlagDetectionResult redFlags = ClinicalRedFlagDetector.Detect(
            userMessage,
            currentAge,
            ledger.ObservationsById.Values.ToList(),
            profile.DateOfBirth);
        RegisterRedFlagProvenance(redFlags, ledger);

        if (redFlags.HasAcuteSymptomRedFlag)
        {
            LogEmergencyShortCircuit(_logger, redFlags.TriggerCodes.Count, detectedLocale);
            return BuildEmergencyShortCircuitResult(redFlags, ledger, currentAge, detectedLocale);
        }

        var toolContext = new ClinicalScopedToolContext(
            scope,
            ledger,
            _evidenceProvider,
            _phiFirewall,
            _piiScrubber,
            knownNames,
            _timeProvider)
        {
            OntologyCatalog = _ontologyCatalog,
        };

        return await RunMarcPipelineAsync(
            toolContext,
            currentAge,
            detectedLocale,
            scrubbedMessage,
            redFlags,
            elicitationBridge,
            ct).ConfigureAwait(false);
    }

    private async Task<ClinicalTurnResultDto> RunMarcPipelineAsync(
        ClinicalScopedToolContext ctx,
        ExactClinicalAge currentAge,
        string detectedLocale,
        string scrubbedMessage,
        ClinicalRedFlagDetectionResult redFlags,
        IElicitationBridge? elicitationBridge,
        CancellationToken ct)
    {
        ClinicalTriagePlanDto triage = await RunTriageStageAsync(ctx, currentAge, detectedLocale, scrubbedMessage, elicitationBridge, ct).ConfigureAwait(false);
        string enrichedPrompt = await MaybeCollectClarificationAsync(triage, scrubbedMessage, detectedLocale, ctx.KnownPatientNames, elicitationBridge, ct).ConfigureAwait(false);

        LabAnalystReportDto labReport = await RunLabAnalystStageAsync(ctx, currentAge, detectedLocale, enrichedPrompt, ct).ConfigureAwait(false);
        List<ClinicalSpecialistKind> specialists = ResolveSpecialists(triage.SelectedSpecialists, currentAge);

        await PrefetchSafeEvidenceAsync(triage.CanonicalEvidenceQueries.Concat(labReport.CanonicalEvidenceQueries), currentAge, ctx, ct).ConfigureAwait(false);
        SpecialistOpinionDto[] opinions = await DispatchSpecialistsParallelAsync(specialists, ctx, currentAge, detectedLocale, enrichedPrompt, labReport, ct).ConfigureAwait(false);

        GroundedClinicalAdviceDto candidate = await RunSynthesisStageAsync(
            ctx,
            currentAge,
            detectedLocale,
            enrichedPrompt,
            redFlags,
            labReport,
            opinions,
            revisionDirectives: null,
            ct).ConfigureAwait(false);

        return await VerifyWithBoundedRevisionOrFallbackAsync(
            candidate,
            ctx,
            currentAge,
            detectedLocale,
            enrichedPrompt,
            redFlags,
            labReport,
            opinions,
            specialists,
            ct).ConfigureAwait(false);
    }

    private async Task<ClinicalTurnResultDto> VerifyWithBoundedRevisionOrFallbackAsync(
        GroundedClinicalAdviceDto initialCandidate,
        ClinicalScopedToolContext ctx,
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

        if (verdict.IsApproved)
        {
            return new ClinicalTurnResultDto(initialCandidate, verdict, redFlags, specialists, false, 0);
        }

        LogRevisionTriggered(_logger, verdict.RevisionDirectives.Count);
        GroundedClinicalAdviceDto revised = await RunSynthesisStageAsync(
            ctx,
            currentAge,
            detectedLocale,
            enrichedPrompt,
            redFlags,
            labReport,
            opinions,
            verdict.RevisionDirectives,
            ct).ConfigureAwait(false);

        EntailmentVerdictDto revisedVerdict = await _entailmentGate
            .VerifyAsync(revised, ctx.Ledger, currentAge, detectedLocale, redFlags, enrichedPrompt, ct, ctx.KnownPatientNames)
            .ConfigureAwait(false);

        if (revisedVerdict.IsApproved)
        {
            return new ClinicalTurnResultDto(revised, revisedVerdict, redFlags, specialists, false, 1);
        }

        LogDeterministicFallback(_logger, revisedVerdict.RevisionDirectives.Count);
        GroundedClinicalAdviceDto safeFallback = BuildDeterministicSafeFallbackAdvice(ctx.Ledger, currentAge, detectedLocale, redFlags);
        return new ClinicalTurnResultDto(safeFallback, revisedVerdict, redFlags, specialists, true, 1);
    }

    private static async Task HydrateDeterministicTurnBaselineAsync(
        IPatientClinicalScope scope,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        DateTimeOffset nowUtc,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames,
        CancellationToken ct)
    {
        IReadOnlyList<LabObservationRecord> labs = await scope.GetLabObservationsAsync(null, null, null, 100, ct).ConfigureAwait(false);
        IReadOnlyList<MedicationRegimenRecord> meds = await scope.GetMedicationsAsync(false, nowUtc, ct).ConfigureAwait(false);
        IReadOnlyList<AnthropometricEntry> anthro = await scope.GetAnthropometricsAsync(null, null, 20, ct).ConfigureAwait(false);
        IReadOnlyList<SymptomEpisodeRecord> symptoms = await scope.GetSymptomEpisodesAsync(true, 20, ct).ConfigureAwait(false);

        ledger.RecordObservations(labs);
        ledger.RecordMedications(meds);
        ledger.RecordAnthropometrics(anthro);
        ledger.RecordSymptoms(symptoms);

        PrecomputeBaselineCalculations(profile, currentAge, labs, meds, anthro, ledger, piiScrubber, knownNames);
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

        EvaluateBaselineLabObservations(profile, currentAge, labs, meds, latestAnthro?.HeightCm, ledger, piiScrubber, knownNames);
    }

    private static void EvaluateBaselineLabObservations(
        PatientProfile profile,
        ExactClinicalAge currentAge,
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
            ExactClinicalAge obsAge = obsDate >= profile.DateOfBirth
                ? ExactClinicalAge.FromBirthDate(profile.DateOfBirth, obsDate)
                : currentAge;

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

    private static async Task EnsureSessionBindingCurrentAsync(
        IPatientClinicalScope scope,
        ExactClinicalAge currentAge,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        CopilotSessionBinding? existing = await scope.GetActiveCopilotSessionAsync(ct).ConfigureAwait(false);
        if (existing is null || existing.ClinicalModeSnapshot != currentAge.Mode)
        {
            string rotatedId = $"clinical-{UuidV7.FormatCanonical(UuidV7.NewUuidV7(nowUtc))}";
            _ = await scope
                .UpsertCopilotSessionAsync(rotatedId, currentAge.Mode, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
        }
    }

    private static void RegisterRedFlagProvenance(ClinicalRedFlagDetectionResult redFlags, ClinicalTurnLedger ledger)
    {
        foreach (string provId in redFlags.TriggeringProvenanceIds)
        {
            ledger.RecordCalculation(provId, "ClinicalPanicThresholdEvaluation");
        }
    }

    private async Task<ClinicalTriagePlanDto> RunTriageStageAsync(
        ClinicalScopedToolContext ctx,
        ExactClinicalAge currentAge,
        string locale,
        string scrubbedMessage,
        IElicitationBridge? elicitationBridge,
        CancellationToken ct)
    {
        var req = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalTriageRouter,
            ModelSlot: AgentModelSlot.PrimaryReasoning,
            SystemInstructions:
                string.Create(CultureInfo.InvariantCulture, $"You are MARC Stage 1 Clinical Intake & Triage Router. Patient mode: {currentAge.Mode} (Age={currentAge.Years}y). ") +
                $"User locale: '{locale}'. Identify required domain specialists, any user hypothesis requiring non-sycophantic verification, " +
                "canonical English PHI-free evidence search terms, and whether one concise localized clarifying question is essential.",
            ScrubbedUserPrompt: scrubbedMessage,
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalTriageRouter, ctx),
            TargetLocale: locale,
            ElicitationBridge: elicitationBridge,
            KnownPatientNames: ctx.KnownPatientNames);

        return await _transport.ExecuteStructuredTurnAsync<ClinicalTriagePlanDto>(req, ct).ConfigureAwait(false);
    }

    private async Task<string> MaybeCollectClarificationAsync(
        ClinicalTriagePlanDto triage,
        string scrubbedMessage,
        string locale,
        IReadOnlySet<string> knownNames,
        IElicitationBridge? bridge,
        CancellationToken ct)
    {
        if (!triage.RequiresClarificationBeforeAdvice
            || bridge is null
            || string.IsNullOrWhiteSpace(triage.ClarifyingQuestionLocalized))
        {
            return scrubbedMessage;
        }

        LanguageVerificationResult qLocale = _languageMirroring.VerifyProseMatchesLocale(triage.ClarifyingQuestionLocalized, locale);
        if (!qLocale.IsCompliant)
        {
            return scrubbedMessage;
        }

        var prompt = new ElicitationPromptDto(
            triage.ClarifyingQuestionLocalized,
            triage.SuggestedQuestionChoices,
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
                "Schwartz vs CKD-EPI eGFR, longitudinal slopes, and Biotin/supplement immunoassay washout checks.",
            ScrubbedUserPrompt: BuildLedgerContextPrompt(prompt, ctx.Ledger, currentAge, locale, _piiScrubber, ctx.KnownPatientNames),
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalLabAnalyst, ctx),
            TargetLocale: locale,
            KnownPatientNames: ctx.KnownPatientNames);

        return await _transport.ExecuteStructuredTurnAsync<LabAnalystReportDto>(req, ct).ConfigureAwait(false);
    }

    private static List<ClinicalSpecialistKind> ResolveSpecialists(
        IReadOnlyList<ClinicalSpecialistKind> requested,
        ExactClinicalAge currentAge)
    {
        var list = requested.Distinct().ToList();
        if (currentAge.IsPediatric && !list.Contains(ClinicalSpecialistKind.Pediatrics))
        {
            list.Add(ClinicalSpecialistKind.Pediatrics);
        }

        if (list.Count == 0)
        {
            list.Add(ClinicalSpecialistKind.EndocrinologyMetabolic);
        }

        return list;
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

        foreach (string candidate in rawQueries.Where(static q => !string.IsNullOrWhiteSpace(q)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3))
        {
            PhiFirewallValidationResult check = _phiFirewall.ValidateRawSearchString(candidate, ctx.KnownPatientNames);
            if (!check.IsAllowed || check.NormalizedCanonicalQuery is null)
            {
                continue;
            }

            var query = new BiomedicalEvidenceQuery(check.NormalizedCanonicalQuery, loincs, [], currentAge.IsPediatric, 4);
            IReadOnlyList<EvidenceChunk> chunks = await _evidenceProvider.SearchAsync(query, ct).ConfigureAwait(false);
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
        var req = new AgentTurnRequest(
            Role: role,
            ModelSlot: AgentModelSlot.PrimaryReasoning,
            SystemInstructions: instructions,
            ScrubbedUserPrompt: sharedContext,
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(role, ctx),
            TargetLocale: locale,
            KnownPatientNames: ctx.KnownPatientNames);

        return _transport.ExecuteStructuredTurnAsync<SpecialistOpinionDto>(req, ct);
    }

    private static (AgentRoleKind Role, string Instructions) GetSpecialistRoleAndInstructions(ClinicalSpecialistKind kind) =>
        kind switch
        {
            ClinicalSpecialistKind.EndocrinologyMetabolic => (
                AgentRoleKind.SpecialistEndocrinology,
                "Endocrinology & Metabolic Specialist: contrast GCK/HNF1A-MODY vs T2D/T1D/LADA, evaluate ApoB/Lp(a)/Non-HDL-C, and screen TSH/fT4 for Biotin immunoassay distortion."),
            ClinicalSpecialistKind.GastroenterologyHepatobiliaryNutrition => (
                AgentRoleKind.SpecialistGastroenterology,
                "GI, Hepatobiliary & Nutrition Specialist: verify celiac tTG-IgA with total serum IgA, evaluate bile acid malabsorption/diarrhea, cholestatic vs hepatocellular patterns, and evidence-based nutrition."),
            ClinicalSpecialistKind.DermatologyTrichology => (
                AgentRoleKind.SpecialistDermatology,
                "Dermatology & Trichology Specialist: differentiate perioral dermatitis (topical/inhaled steroid rebound hazard) vs rosacea/acne, telogen effluvium vs AGA, and Biotin lab hold warnings."),
            _ => (
                AgentRoleKind.SpecialistPediatrics,
                "Pediatrics Specialist (<18y mandatory): enforce CALIPER age/Tanner intervals (including physiological osteoblastic ALP elevation), Bedside Schwartz eGFR, WHO/CDC growth Z-scores, and weight-based mg/kg ceilings."),
        };

    private Task<GroundedClinicalAdviceDto> RunSynthesisStageAsync(
        ClinicalScopedToolContext ctx,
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
        sb.AppendLine(CultureInfo.InvariantCulture, $"RequiredDisclaimer: {SafetyDisclaimers.GetClinicalDisclaimer(locale, currentAge.IsPediatric)}");
        if (redFlags.IsEmergencyTriggered)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"RequiredEmergencyBanner: {SafetyDisclaimers.GetEmergencyClinicalBanner(locale, redFlags.TriggerCodes)}");
        }

        if (revisionDirectives is { Count: > 0 })
        {
            string rawDirectivesJson = JsonSerializer.Serialize(revisionDirectives);
            sb.AppendLine("MANDATORY_REVISION_DIRECTIVES: " + _piiScrubber.ScrubJsonPreservingStructure(rawDirectivesJson, ctx.KnownPatientNames));
        }

        var req = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalSynthesis,
            ModelSlot: AgentModelSlot.PrimaryReasoning,
            SystemInstructions:
                $"You are MARC Stage 4 Clinical Synthesis Communicator. Output 100% in locale '{locale}'. " +
                "Every ClinicalClaimDto MUST cite valid in-turn LabObservationIds, CalculationProvenanceIds, and/or EvidenceChunkIds from the ledger. " +
                "Address contradicted user misconceptions non-sycophantically via PremiseEvaluation.",
            ScrubbedUserPrompt: sb.ToString(),
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalSynthesis, ctx),
            TargetLocale: locale,
            KnownPatientNames: ctx.KnownPatientNames);

        return _transport.ExecuteStructuredTurnAsync<GroundedClinicalAdviceDto>(req, ct);
    }

    private static string BuildLedgerContextPrompt(
        string scrubbedMessage,
        ClinicalTurnLedger ledger,
        ExactClinicalAge currentAge,
        string locale,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine(CultureInfo.InvariantCulture, $"DetectedUserLocale: {locale}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"PatientAge: {currentAge.Years}y {currentAge.Months}m (Mode={currentAge.Mode}, IsPediatric={currentAge.IsPediatric})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"UserMessage: {scrubbedMessage}");
        sb.AppendLine("AvailableLabObservationIds: " + string.Join(", ", ledger.ObservationsById.Values.Select(o =>
            FormatObservationLedgerSummary(o, piiScrubber, knownPatientNames))));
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

        sb.AppendLine("AvailableCalculationProvenanceIds: " + string.Join(", ", ledger.CalculationsByProvenanceId.Select(kv =>
            string.Create(CultureInfo.InvariantCulture, $"{kv.Key}:{piiScrubber.Scrub(kv.Value, knownPatientNames)}"))));
        sb.AppendLine("AvailableEvidenceChunkIds: " + string.Join(", ", ledger.EvidenceChunksById.Values.Select(c =>
            string.Create(CultureInfo.InvariantCulture, $"{UuidV7.FormatCanonical(c.ChunkId)}[{c.Provider}:{piiScrubber.Scrub(c.Title, knownPatientNames)}]"))));
        return sb.ToString();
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

        string emergencyStatement = locale switch
        {
            LanguageMirroringService.RussianLocale =>
                "Выявлены острые угрожающие симптомы, требующие немедленного вызова скорой медицинской помощи (112 / 103) или очного осмотра в отделении неотложной помощи до любого планового разбора анализов.",
            LanguageMirroringService.CzechLocale =>
                "Byly rozpoznány akutní varovné příznaky vyžadující okamžité přivolání zdravotnické záchranné služby (155 / 112) nebo vyšetření na urgentním příjmu před jakoukoli běžnou interpretací nálezů.",
            _ =>
                "Acute clinical red-flag symptoms were detected and require immediate emergency medical evaluation (112 / 911 / 155) prior to routine outpatient interpretation.",
        };

        var claim = new ClinicalClaimDto(
            ClaimId: claimId,
            Section: ClinicalAdviceSection.ActionPlan,
            Kind: ClinicalClaimKind.InterferenceOrSafety,
            Statement: emergencyStatement,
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

    private GroundedClinicalAdviceDto BuildDeterministicSafeFallbackAdvice(
        ClinicalTurnLedger ledger,
        ExactClinicalAge currentAge,
        string locale,
        ClinicalRedFlagDetectionResult redFlags)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        Guid claimId = UuidV7.NewUuidV7(nowUtc);
        List<Guid> obsIds = ledger.ObservationsById.Keys.Take(5).ToList();
        List<string> calcIds = ledger.CalculationsByProvenanceId.Keys.Take(3).ToList();

        string safeText = locale switch
        {
            LanguageMirroringService.RussianLocale =>
                string.Create(CultureInfo.InvariantCulture, $"Автоматическая проверка достоверности ограничила свободную интерпретацию: проверено {ledger.ObservationsById.Count} лабораторных записей и {ledger.CalculationsByProvenanceId.Count} детерминированных расчётов. Пожалуйста, обсудите эти показатели напрямую с лечащим врачом."),
            LanguageMirroringService.CzechLocale =>
                string.Create(CultureInfo.InvariantCulture, $"Bezpečnostní kontrola omezila volnou interpretaci: bylo ověřeno {ledger.ObservationsById.Count} laboratorních záznamů a {ledger.CalculationsByProvenanceId.Count} deterministických výpočtů. Proberte prosím tyto výsledky přímo s ošetřujícím lékařem."),
            _ =>
                string.Create(CultureInfo.InvariantCulture, $"Automated clinical safety verification restricted narrative synthesis: {ledger.ObservationsById.Count} verified laboratory records and {ledger.CalculationsByProvenanceId.Count} deterministic calculations are on file. Please review these results directly with a licensed clinician."),
        };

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

    [LoggerMessage(EventId = 4201, Level = LogLevel.Warning, Message = "Acute clinical red-flag short-circuit triggered ({TriggerCount} codes) for locale '{Locale}'.")]
    private static partial void LogEmergencyShortCircuit(ILogger logger, int triggerCount, string locale);

    [LoggerMessage(EventId = 4202, Level = LogLevel.Information, Message = "ClinicalEntailmentGate blocked initial synthesis with {DirectiveCount} directives; executing bounded 1-pass revision.")]
    private static partial void LogRevisionTriggered(ILogger logger, int directiveCount);

    [LoggerMessage(EventId = 4203, Level = LogLevel.Warning, Message = "ClinicalEntailmentGate blocked revised synthesis ({DirectiveCount} directives); emitting deterministic safe grounded fallback.")]
    private static partial void LogDeterministicFallback(ILogger logger, int directiveCount);
}
