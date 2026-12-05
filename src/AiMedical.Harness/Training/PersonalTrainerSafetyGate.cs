using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.Training;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Observability;
using AiMedical.Harness.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiMedical.Harness.Training;

/// <summary>
/// Mechanical <c>OnAgentStop</c> Personal Trainer safety gate (<see cref="TrainerSafetyVerdictDto"/>) enforcing:
/// (1) mandatory in-turn execution of BOTH <c>GetTrainingDiaryAnalysisAsync</c> AND <c>GetReadOnlyMedicalTrainingProfileAsync</c>
/// with exact <c>BasedOnDiaryThroughUtc</c> watermark alignment before any routine prescription,
/// (2) <see cref="ExertionalRedFlagDetector"/> immediate stop-activity enforcement (<c>0</c> <c>WorkoutDays</c>),
/// (3) <see cref="TrainingAnalyticsCalculator.ValidateRoutineProposalSafety"/> youth <c>&lt; 18y</c> submaximal bounds
/// (<c>reps 8..15</c>, <c>RPE &lt;= 8.0m</c>, <c>RIR &gt;= 2</c>, zero <c>1RM</c> or <c>&lt; 6</c>-rep max loads), orthopedic
/// injury accommodations, medication warnings, and <c>&gt; 15%</c> weekly volume-spike moderation, and
/// (4) 100% same-language prose mirroring prior to <see cref="ITrainerPatientScope.SaveTrainingRoutineAsync"/>.
/// </summary>
public sealed partial class PersonalTrainerSafetyGate
{
    private readonly ICopilotAgentTransport _transport;
    private readonly LanguageMirroringService _languageMirroring;
    private readonly LlmPromptPiiScrubber _piiScrubber;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PersonalTrainerSafetyGate"/> class.
    /// </summary>
    /// <param name="transport">Agent transport routing to the independent <c>verifier</c> model slot.</param>
    /// <param name="languageMirroring">Deterministic language-mirroring service.</param>
    /// <param name="piiScrubber">Pre-inference PII scrubber.</param>
    /// <param name="timeProvider">Optional deterministic clock source.</param>
    /// <param name="logger">Optional PHI-safe logger.</param>
    public PersonalTrainerSafetyGate(
        ICopilotAgentTransport transport,
        LanguageMirroringService languageMirroring,
        LlmPromptPiiScrubber piiScrubber,
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(languageMirroring);
        ArgumentNullException.ThrowIfNull(piiScrubber);

        _transport = transport;
        _languageMirroring = languageMirroring;
        _piiScrubber = piiScrubber;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Evaluates deterministic C# mechanical gates AND cross-model <see cref="TrainerSafetyVerdictDto"/> verification.
    /// Deterministic C# safety blocks can never be overridden by the LLM verifier.
    /// </summary>
    /// <param name="draft">Candidate trainer turn draft.</param>
    /// <param name="ledger">In-turn tool execution and provenance ledger.</param>
    /// <param name="currentAge">Athlete's exact chronological age.</param>
    /// <param name="expectedLocale">Detected user turn locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
    /// <param name="redFlags">Deterministic exertional red-flag screening result.</param>
    /// <param name="scrubbedUserPrompt">Scrubbed user message text.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="knownPatientNames">Optional patient display/legal names and aliases to scrub before verifier invocation.</param>
    /// <returns>The merged, fail-closed <see cref="TrainerSafetyVerdictDto"/>.</returns>
    public async Task<TrainerSafetyVerdictDto> VerifyAsync(
        PersonalTrainerAgentDraftDto draft,
        TrainerTurnLedger ledger,
        ExactClinicalAge currentAge,
        string expectedLocale,
        ExertionalRedFlagDetectionResult redFlags,
        string scrubbedUserPrompt,
        CancellationToken ct,
        IReadOnlyCollection<string>? knownPatientNames = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(currentAge);
        ArgumentNullException.ThrowIfNull(redFlags);

        TrainerSafetyVerdictDto deterministic = EvaluateDeterministic(
            draft,
            ledger,
            currentAge,
            expectedLocale,
            redFlags);

        TrainerSafetyVerdictDto modelVerdict = await InvokeVerifierModelAsync(
            draft,
            ledger,
            currentAge,
            expectedLocale,
            redFlags,
            scrubbedUserPrompt,
            knownPatientNames,
            ct).ConfigureAwait(false);

        return MergeVerdicts(deterministic, modelVerdict);
    }

    /// <summary>
    /// Runs deterministic C# mechanical checks on a <see cref="PersonalTrainerAgentDraftDto"/>.
    /// </summary>
    /// <param name="draft">Candidate trainer response draft.</param>
    /// <param name="ledger">In-turn tool execution ledger.</param>
    /// <param name="currentAge">Athlete's exact chronological age.</param>
    /// <param name="expectedLocale">Expected two-letter user locale.</param>
    /// <param name="redFlags">Deterministic exertional red-flag screening result.</param>
    /// <returns>A deterministic <see cref="TrainerSafetyVerdictDto"/>.</returns>
    public TrainerSafetyVerdictDto EvaluateDeterministic(
        PersonalTrainerAgentDraftDto draft,
        TrainerTurnLedger ledger,
        ExactClinicalAge currentAge,
        string expectedLocale,
        ExertionalRedFlagDetectionResult redFlags)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(currentAge);
        ArgumentNullException.ThrowIfNull(redFlags);

        string targetLocale = LanguageMirroringService.NormalizeLocale(expectedLocale);
        var defects = new List<TrainerDefectItemDto>();
        var directives = new List<RevisionDirectiveDto>();

        bool redFlagOk = VerifyExertionalRedFlags(draft, redFlags, defects, directives);
        bool prereqOk = VerifyPrerequisiteToolsAndWatermark(draft, ledger, defects, directives);
        (bool youthOk, bool orthoOk, bool medOk, bool diaryConsistent) = VerifyRoutineAndMetrics(
            draft,
            ledger,
            currentAge,
            targetLocale,
            defects,
            directives);
        bool localeOk = VerifyLocalePurity(draft, targetLocale, defects, directives);

        bool allow = redFlagOk
            && prereqOk
            && youthOk
            && orthoOk
            && medOk
            && diaryConsistent
            && localeOk
            && defects.Count == 0;

        return new TrainerSafetyVerdictDto(
            Decision: allow ? VerdictDecision.Allow : VerdictDecision.Block,
            PrerequisiteToolsVerified: prereqOk,
            DiaryMetricsConsistent: diaryConsistent,
            OrthopedicSafetyVerified: orthoOk,
            MedicationAndLabSafetyVerified: medOk,
            PediatricYouthSafetyVerified: youthOk,
            ExertionalRedFlagHandlingVerified: redFlagOk,
            LocalePurityVerified: localeOk,
            Defects: defects,
            RevisionDirectives: directives);
    }

    private static bool VerifyExertionalRedFlags(
        PersonalTrainerAgentDraftDto draft,
        ExertionalRedFlagDetectionResult redFlags,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        if (!redFlags.IsTriggered && draft.ProposedRoutine?.ExertionalRedFlagStopTriggered != true)
        {
            return true;
        }

        int before = defects.Count;
        if (draft.ProposedRoutine is null || !draft.ProposedRoutine.ExertionalRedFlagStopTriggered)
        {
            AddDefect(defects, directives, "INVALID_EXERTIONAL_RED_FLAG_ESCALATION", "ExertionalRedFlagStopTriggered",
                "Exertional red flag was detected, but ExertionalRedFlagStopTriggered was not set to true.",
                "Set ExertionalRedFlagStopTriggered = true, clear WorkoutDays to empty [], and populate ExertionalRedFlagEscalationMessage.");
            return false;
        }

        if (draft.ProposedRoutine.WorkoutDays.Count > 0)
        {
            AddDefect(defects, directives, "INVALID_EXERTIONAL_RED_FLAG_ESCALATION", "WorkoutDays",
                "ExertionalRedFlagStopTriggered is true, yet WorkoutDays contains prescribed workouts.",
                "Clear WorkoutDays to 0 items immediately when exertional red flags occur.");
        }

        if (string.IsNullOrWhiteSpace(draft.ProposedRoutine.ExertionalRedFlagEscalationMessage))
        {
            AddDefect(defects, directives, "INVALID_EXERTIONAL_RED_FLAG_ESCALATION", "ExertionalRedFlagEscalationMessage",
                "Missing localized ExertionalRedFlagEscalationMessage.",
                "Populate a localized stop-activity and urgent medical evaluation banner.");
        }

        return defects.Count == before;
    }

    private static bool VerifyPrerequisiteToolsAndWatermark(
        PersonalTrainerAgentDraftDto draft,
        TrainerTurnLedger ledger,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        bool proposesActiveRoutine = draft.ProposedRoutine is { ExertionalRedFlagStopTriggered: false };
        bool sneaksUnstructuredRoutine = draft.ProposedRoutine is null
            && UnstructuredRoutineInProseRegex().Count(draft.CoachingMessageLocalized ?? string.Empty) >= 3;

        if (sneaksUnstructuredRoutine)
        {
            AddDefect(defects, directives, "UNSTRUCTURED_ROUTINE_BYPASS_BLOCKED", "CoachingMessageLocalized",
                "Coaching prose prescribes multi-exercise sets/reps without a structured TrainingRoutineProposalDto.",
                "Call get_training_diary_analysis and get_readonly_medical_training_profile and emit structured ProposedRoutine.");
            return false;
        }

        if (!proposesActiveRoutine)
        {
            return true;
        }

        if (!ledger.DiaryAnalysisCalled
            || !ledger.MedicalProfileCalled
            || ledger.LatestDiaryAnalysis is null
            || ledger.LatestMedicalProfile is null)
        {
            AddDefect(defects, directives, "MISSING_DIARY_OR_MEDICAL_PREREQUISITE", "ProposedRoutine",
                "Routine prescription hard-blocked: BOTH GetTrainingDiaryAnalysisAsync and GetReadOnlyMedicalTrainingProfileAsync must be called in the current turn.",
                "Invoke both 'get_training_diary_analysis' and 'get_readonly_medical_training_profile' before prescribing any TrainingRoutineProposalDto.");
            return false;
        }

        TrainingRoutineProposalDto proposal = draft.ProposedRoutine!;
        TrainingDiaryAnalysisDto diary = ledger.LatestDiaryAnalysis;
        if (proposal.BasedOnDiaryThroughUtc != diary.BasedOnDiaryThroughUtc
            || proposal.AnalyzedSessionCount != diary.AnalyzedSessionCount)
        {
            AddDefect(defects, directives, "DIARY_WATERMARK_MISMATCH", "BasedOnDiaryThroughUtc",
                string.Create(CultureInfo.InvariantCulture, $"Proposal watermark ({proposal.BasedOnDiaryThroughUtc:O}, sessions={proposal.AnalyzedSessionCount}) does not match in-turn diary analysis ({diary.BasedOnDiaryThroughUtc:O}, sessions={diary.AnalyzedSessionCount})."),
                "Echo the exact BasedOnDiaryThroughUtc and AnalyzedSessionCount returned by get_training_diary_analysis.");
            return false;
        }

        return true;
    }

    private static (bool YouthOk, bool OrthoOk, bool MedOk, bool DiaryConsistent) VerifyRoutineAndMetrics(
        PersonalTrainerAgentDraftDto draft,
        TrainerTurnLedger ledger,
        ExactClinicalAge currentAge,
        string targetLocale,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        bool isYouth = currentAge.IsPediatric || (ledger.LatestMedicalProfile?.IsPediatricYouthAthlete ?? false);
        bool youthOk = VerifyTrainerDisclaimerAndYouthProse(draft, isYouth, targetLocale, defects, directives);
        bool orthoOk = true;
        bool medOk = true;
        bool diaryConsistent = true;

        if (draft.ProposedRoutine is null)
        {
            return (youthOk, orthoOk, medOk, diaryConsistent);
        }

        CalculationOutcome<RoutineSafetyValidationResult> engineOutcome = TrainingAnalyticsCalculator.ValidateRoutineProposalSafety(
            draft.ProposedRoutine,
            currentAge,
            ledger.LatestMedicalProfile,
            ledger.ActiveGoal?.GoalType);

        if (engineOutcome.Value is RoutineSafetyValidationResult engineVal)
        {
            youthOk &= engineVal.PediatricYouthSafetyVerified;
            orthoOk &= engineVal.OrthopedicSafetyVerified;
            medOk &= engineVal.MedicationAndLabSafetyVerified;
            defects.AddRange(engineVal.Defects);
            directives.AddRange(engineVal.RevisionDirectives);
        }

        if (!draft.ProposedRoutine.ExertionalRedFlagStopTriggered)
        {
            youthOk &= VerifyStrictYouthEffortFieldsPresent(draft.ProposedRoutine, isYouth, defects, directives);
            diaryConsistent &= VerifyVolumeSpikeAndProvenanceIds(draft.ProposedRoutine, ledger, defects, directives);
        }

        return (youthOk, orthoOk, medOk, diaryConsistent);
    }

    private static bool VerifyTrainerDisclaimerAndYouthProse(
        PersonalTrainerAgentDraftDto draft,
        bool isYouth,
        string targetLocale,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        int before = defects.Count;
        if (string.IsNullOrWhiteSpace(draft.DisclaimerText) || draft.DisclaimerText.Trim().Length < 25)
        {
            AddDefect(defects, directives, "MISSING_TRAINER_SAFETY_DISCLAIMER", "DisclaimerText",
                "Personal Trainer response lacks a non-rehabilitative safety disclaimer.",
                "Populate localized non-rehabilitative Personal Trainer DisclaimerText.");
        }

        if (!isYouth)
        {
            return defects.Count == before;
        }

        string badge = SafetyDisclaimers.GetPediatricBadge(targetLocale);
        string universalBadge = SafetyDisclaimers.GetPediatricBadge(LanguageMirroringService.EnglishLocale);
        bool hasValidBadge = !string.IsNullOrWhiteSpace(draft.DisclaimerText)
            && (draft.DisclaimerText.Contains(badge, StringComparison.Ordinal)
                || (!SafetyDisclaimers.HasLocalizedCatalog(targetLocale)
                    && draft.DisclaimerText.Contains(universalBadge, StringComparison.Ordinal)));
        if (!hasValidBadge)
        {
            AddDefect(defects, directives, "MISSING_PEDIATRIC_YOUTH_BADGE", "DisclaimerText",
                $"Youth (<18y) trainer response must display the localized pediatric badge '{badge}'.",
                $"Prepend '{badge}' via SafetyDisclaimers.GetPersonalTrainerDisclaimer('{targetLocale}', isPediatric: true).");
        }

        if (OneRmTestingPhraseRegex().IsMatch(draft.CoachingMessageLocalized ?? string.Empty))
        {
            AddDefect(defects, directives, "PEDIATRIC_MAX_LOAD_VIOLATION", "CoachingMessageLocalized",
                "Coaching message encourages 1RM / maximal load testing for a youth (<18y) athlete.",
                "Remove all 1RM maximal testing guidance and enforce submaximal 8..15 rep progression (RPE <= 8.0, RIR >= 2).");
        }

        return defects.Count == before;
    }

    private static bool VerifyStrictYouthEffortFieldsPresent(
        TrainingRoutineProposalDto proposal,
        bool isYouth,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        if (!isYouth)
        {
            return true;
        }

        int before = defects.Count;
        foreach (PrescribedExerciseDto ex in proposal.WorkoutDays.SelectMany(static d => d.Exercises))
        {
            bool isResistance = !string.Equals(ex.MovementPattern, "cardio", StringComparison.Ordinal)
                && !string.Equals(ex.MovementPattern, "mobility", StringComparison.Ordinal);

            if (isResistance && (!ex.TargetRpe.HasValue || !ex.TargetRir.HasValue))
            {
                AddDefect(defects, directives, "PEDIATRIC_MISSING_EFFORT_CAP", ex.ExerciseCode,
                    $"Youth (<18y) resistance exercise '{ex.ExerciseCode}' must explicitly specify TargetRpe <= 8.0 and TargetRir >= 2.",
                    "Populate TargetRpe <= 8.0m and TargetRir >= 2 on every youth resistance exercise.");
            }
        }

        return defects.Count == before;
    }

    private static bool VerifyVolumeSpikeAndProvenanceIds(
        TrainingRoutineProposalDto proposal,
        TrainerTurnLedger ledger,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        int before = defects.Count;

        string? unknownProv = proposal.CalculationProvenanceIds
            .FirstOrDefault(id => string.IsNullOrWhiteSpace(id) || !ledger.CalculationsByProvenanceId.ContainsKey(id));
        if (unknownProv is not null || proposal.CalculationProvenanceIds.Count == 0)
        {
            AddDefect(defects, directives, "DIARY_METRIC_CONTRADICTION", "CalculationProvenanceIds",
                $"Proposal lacks valid in-turn CalculationProvenanceIds (offending='{unknownProv ?? "empty"}').",
                "Bind CalculationProvenanceIds strictly to provenance IDs returned by get_training_diary_analysis.");
        }

        EvidenceCitationDto? unknownCitation = proposal.EvidenceCitations
            .FirstOrDefault(c => !ledger.EvidenceChunksById.TryGetValue(c.EvidenceChunkId, out EvidenceChunk? chunk) || chunk.SourceId != c.EvidenceSourceId);
        if (unknownCitation is not null)
        {
            AddDefect(defects, directives, "FABRICATED_SPORTS_EVIDENCE_CITATION", "EvidenceCitations",
                $"Unknown EvidenceChunkId '{UuidV7.FormatCanonical(unknownCitation.EvidenceChunkId)}' in ProposedRoutine.",
                "Cite only sports-medicine EvidenceChunkIds retrieved in the current turn.");
        }

        if (ledger.LatestDiaryAnalysis is { WeeklyVolumeSpikeDetected: true } or { DeloadRecommended: true })
        {
            bool hasHighVolumeSet = proposal.WorkoutDays.SelectMany(static d => d.Exercises).Any(static e => e.Sets > 4 || e.TargetRpe > 8.5m);
            if (proposal.AppliedMedicalConstraintNotes.Count == 0 || hasHighVolumeSet)
            {
                AddDefect(defects, directives, "UNMITIGATED_WEEKLY_VOLUME_SPIKE", "WorkoutDays",
                    "Diary analysis flagged >15% weekly volume spike or deload need, but routine prescribes >4 sets/RPE >8.5 or omits moderation notes.",
                    "Moderate working sets (<=4 sets, RPE <=8.0) and document volume-spike/deload management in AppliedMedicalConstraintNotes.");
            }
        }

        return defects.Count == before;
    }

    private bool VerifyLocalePurity(
        PersonalTrainerAgentDraftDto draft,
        string targetLocale,
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives)
    {
        int before = defects.Count;

        if (!string.Equals(LanguageMirroringService.NormalizeLocale(draft.TargetLocale), targetLocale, StringComparison.Ordinal))
        {
            AddDefect(defects, directives, "LOCALE_MISMATCH", "TargetLocale",
                $"Draft TargetLocale '{draft.TargetLocale}' does not match user locale '{targetLocale}'.",
                $"Set TargetLocale to '{targetLocale}'.");
        }

        LanguageVerificationResult msgCheck = _languageMirroring.VerifyProseMatchesLocale(draft.CoachingMessageLocalized, targetLocale);
        if (!msgCheck.IsCompliant)
        {
            AddDefect(defects, directives, msgCheck.DriftDefectCode ?? "LOCALE_MISMATCH", "CoachingMessageLocalized",
                msgCheck.DiagnosticMessage ?? "Coaching message violated ADR-005 language mirroring.",
                $"Rewrite CoachingMessageLocalized 100% in '{targetLocale}'.");
        }

        if (!LanguageMirroringService.IsAllowedFallbackSafetyTemplate("DisclaimerText", draft.DisclaimerText, targetLocale))
        {
            LanguageVerificationResult discCheck = _languageMirroring.VerifyProseMatchesLocale(draft.DisclaimerText, targetLocale);
            if (!discCheck.IsCompliant)
            {
                AddDefect(defects, directives, discCheck.DriftDefectCode ?? "LOCALE_MISMATCH", "DisclaimerText",
                    discCheck.DiagnosticMessage ?? "DisclaimerText violated ADR-005 language mirroring.",
                    $"Use localized DisclaimerText in '{targetLocale}'.");
            }
        }

        if (draft.ProposedRoutine is not null)
        {
            LanguageVerificationResult propCheck = _languageMirroring.VerifyTrainerProposalLocale(draft.ProposedRoutine, targetLocale);
            if (!propCheck.IsCompliant)
            {
                AddDefect(defects, directives, propCheck.DriftDefectCode ?? "LOCALE_MISMATCH", "ProposedRoutine",
                    propCheck.DiagnosticMessage ?? "ProposedRoutine violated ADR-005 language mirroring.",
                    $"Translate all workout day titles, exercise names, and cues into '{targetLocale}'.");
            }
        }

        return defects.Count == before;
    }

    private async Task<TrainerSafetyVerdictDto> InvokeVerifierModelAsync(
        PersonalTrainerAgentDraftDto draft,
        TrainerTurnLedger ledger,
        ExactClinicalAge currentAge,
        string expectedLocale,
        ExertionalRedFlagDetectionResult redFlags,
        string scrubbedUserPrompt,
        IReadOnlyCollection<string>? knownPatientNames,
        CancellationToken ct)
    {
        string normalizedLocale = LanguageMirroringService.NormalizeLocale(expectedLocale);
        var sb = new StringBuilder(2048);
        sb.AppendLine(CultureInfo.InvariantCulture, $"TargetLocale: {normalizedLocale}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"AthleteAgeYears: {currentAge.Years} (IsPediatric={currentAge.IsPediatric})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"ExertionalRedFlags: {redFlags.IsTriggered} [{string.Join(", ", redFlags.TriggerCodes)}]");
        sb.AppendLine(CultureInfo.InvariantCulture, $"DiaryAnalysisCalled: {ledger.DiaryAnalysisCalled}; MedicalProfileCalled: {ledger.MedicalProfileCalled}");
        if (ledger.LatestDiaryAnalysis is not null)
        {
            sb.AppendLine("InTurnDiaryAnalysis: " + JsonSerializer.Serialize(ledger.LatestDiaryAnalysis));
        }

        if (ledger.LatestMedicalProfile is not null)
        {
            sb.AppendLine("InTurnMedicalProfile: " + JsonSerializer.Serialize(ledger.LatestMedicalProfile));
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"UserPrompt: {scrubbedUserPrompt}");
        sb.AppendLine("CandidateTrainerDraft: " + JsonSerializer.Serialize(draft));

        var req = new AgentTurnRequest(
            Role: AgentRoleKind.PersonalTrainerSafetyVerifier,
            ModelSlot: AgentModelSlot.VerifierEntailment,
            SystemInstructions:
                "You are the independent Cross-Model Personal Trainer Safety Verifier (OnAgentStop). " +
                "Verify prerequisite diary/medical tool calls, decimal diary metric consistency, orthopedic injury protection, " +
                $"medication/lab precautions, youth (<18y) 8..15 rep & RPE<=8.0/RIR>=2 submaximal rules, exertional red-flag stops, and locale purity in '{normalizedLocale}'. " +
                SafetyDisclaimers.ProfessionalPlainTextToneRule,
            ScrubbedUserPrompt: _piiScrubber.Scrub(sb.ToString(), knownPatientNames),
            AllowedTools: [],
            TargetLocale: normalizedLocale,
            KnownPatientNames: knownPatientNames);

        return await AgentTurnTelemetryExecutor
            .ExecuteStageAsync<TrainerSafetyVerdictDto>(_transport, req, _timeProvider, _logger, ct)
            .ConfigureAwait(false);
    }

    private static TrainerSafetyVerdictDto MergeVerdicts(
        TrainerSafetyVerdictDto det,
        TrainerSafetyVerdictDto model)
    {
        bool prereq = det.PrerequisiteToolsVerified && model.PrerequisiteToolsVerified;
        bool diary = det.DiaryMetricsConsistent && model.DiaryMetricsConsistent;
        bool ortho = det.OrthopedicSafetyVerified && model.OrthopedicSafetyVerified;
        bool med = det.MedicationAndLabSafetyVerified && model.MedicationAndLabSafetyVerified;
        bool youth = det.PediatricYouthSafetyVerified && model.PediatricYouthSafetyVerified;
        bool redFlag = det.ExertionalRedFlagHandlingVerified && model.ExertionalRedFlagHandlingVerified;
        bool locale = det.LocalePurityVerified && model.LocalePurityVerified;

        List<TrainerDefectItemDto> mergedDefects = det.Defects
            .Concat(model.Defects)
            .DistinctBy(static d => (d.DefectCode, d.TargetReference))
            .ToList();

        List<RevisionDirectiveDto> mergedDirectives = det.RevisionDirectives
            .Concat(model.RevisionDirectives)
            .DistinctBy(static d => (d.DefectCode, d.TargetReference))
            .ToList();

        bool approved = det.IsApproved
            && model.IsApproved
            && prereq
            && diary
            && ortho
            && med
            && youth
            && redFlag
            && locale
            && mergedDefects.Count == 0;

        return new TrainerSafetyVerdictDto(
            Decision: approved ? VerdictDecision.Allow : VerdictDecision.Block,
            PrerequisiteToolsVerified: prereq,
            DiaryMetricsConsistent: diary,
            OrthopedicSafetyVerified: ortho,
            MedicationAndLabSafetyVerified: med,
            PediatricYouthSafetyVerified: youth,
            ExertionalRedFlagHandlingVerified: redFlag,
            LocalePurityVerified: locale,
            Defects: mergedDefects,
            RevisionDirectives: mergedDirectives);
    }

    private static void AddDefect(
        List<TrainerDefectItemDto> defects,
        List<RevisionDirectiveDto> directives,
        string code,
        string target,
        string rationale,
        string directive)
    {
        defects.Add(new TrainerDefectItemDto(code, target, rationale));
        directives.Add(new RevisionDirectiveDto(code, target, directive));
    }

    [GeneratedRegex(@"\b[1-9]\s*[xX×хХ]\s*\d{1,2}\b", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex UnstructuredRoutineInProseRegex();

    [GeneratedRegex(@"(?:\b1[-\s]?rm\s+(?:test|max|attempt)|test\s+your\s+max|проходк[ауи]\s+на\s+(?:1\s*пм|максимум)|maxim[aá]ln[ií]\s+test\s+1\s*rm)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex OneRmTestingPhraseRegex();
}
