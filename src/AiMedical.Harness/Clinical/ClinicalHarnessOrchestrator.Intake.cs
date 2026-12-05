using System.Globalization;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Steward;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Clinical;

public sealed partial class ClinicalHarnessOrchestrator
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal tool context factory forwarding per-turn scope, ledger, and SPEC-13 Mini App bridge.")]
    private ClinicalScopedToolContext CreateTurnToolContext(
        IPatientClinicalScope scope,
        ClinicalTurnLedger ledger,
        IReadOnlySet<string> knownNames,
        SpecialistPersonaKind activePersona,
        string detectedLocale,
        ISpecialistConsultationBroker? consultationBroker,
        ITurnProgressSink? progressSink,
        ClinicalDataDomainAvailability dataAvailability,
        StewardClinicalPassportDto stewardPassport,
        IReadOnlyList<AgentImageAttachment>? imageAttachments,
        IMiniAppIntakeBridge? miniAppIntakeBridge) =>
        new(scope, ledger, _evidenceProvider, _phiFirewall, _piiScrubber, knownNames, _timeProvider)
        {
            OntologyCatalog = _ontologyCatalog,
            ActivePersona = activePersona,
            TargetLocale = detectedLocale,
            ConsultationBroker = consultationBroker,
            ProgressSink = progressSink,
            AvailableDataDomains = dataAvailability,
            StewardPassport = stewardPassport,
            ImageAttachments = imageAttachments,
            MiniAppIntakeBridge = miniAppIntakeBridge,
        };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Evaluates synchronous vs parked present_intake_form outcomes and mandatory post-intake red-flag re-checks (F5, F12).")]
    private bool TryHandleCapturedIntakeStageOutcome(
        ClinicalScopedToolContext ctx,
        ClinicalTriagePlanDto triage,
        PatientProfile activeProfile,
        ExactClinicalAge currentAge,
        string detectedLocale,
        string scrubbedMessage,
        ref ClinicalRedFlagDetectionResult redFlags,
        out string? syncIntakeSuffix,
        out ClinicalTurnResultDto? terminalOrParkedResult)
    {
        syncIntakeSuffix = null;
        terminalOrParkedResult = null;

        if (ctx.IntakeBudget.CapturedRequest is not { } captured)
        {
            return false;
        }

        if (ctx.IntakeBudget.SynchronousSubmission is { } syncSub)
        {
            ctx.Ledger.RecordIntakeSubmission(syncSub, _piiScrubber, ctx.KnownPatientNames);
            ClinicalRedFlagDetectionResult postIntakeFlags = ClinicalRedFlagDetector.Detect(
                scrubbedMessage,
                syncSub.Payload,
                currentAge,
                ctx.Ledger.ObservationsById.Values.ToList(),
                activeProfile.DateOfBirth);
            RegisterRedFlagProvenance(postIntakeFlags, ctx.Ledger);
            redFlags = postIntakeFlags;

            if (postIntakeFlags.HasAcuteSymptomRedFlag)
            {
                terminalOrParkedResult = RecordAndBuildEmergencyResult(postIntakeFlags, ctx.Ledger, currentAge, detectedLocale);
                return true;
            }

            syncIntakeSuffix = FormatScrubbedIntakeLine(syncSub, _piiScrubber, ctx.KnownPatientNames);
            return false;
        }

        terminalOrParkedResult = BuildParkedIntakeTurnResult(captured, triage, ctx.Ledger, redFlags, currentAge, detectedLocale);
        return true;
    }

    private ClinicalTurnResultDto RecordAndBuildEmergencyResult(
        ClinicalRedFlagDetectionResult redFlags,
        ClinicalTurnLedger ledger,
        ExactClinicalAge currentAge,
        string detectedLocale)
    {
        LogEmergencyShortCircuit(_logger, redFlags.TriggerCodes.Count, detectedLocale);
        AiMedicalTelemetry.RecordClaimGroundingRatio(1.0);
        AiMedicalTelemetry.RecordClinicalGateVerdict("emergency", "allow", AiMedicalTelemetry.OutcomeEmergencyShortCircuit);
        LogClinicalGateVerdict(_logger, "emergency", "allow", AiMedicalTelemetry.OutcomeEmergencyShortCircuit, 1.0, "NONE");
        return BuildEmergencyShortCircuitResult(redFlags, ledger, currentAge, detectedLocale);
    }

    private ClinicalTurnResultDto BuildParkedIntakeTurnResult(
        IntakeFormRequestDto captured,
        ClinicalTriagePlanDto triage,
        ClinicalTurnLedger ledger,
        ClinicalRedFlagDetectionResult redFlags,
        ExactClinicalAge currentAge,
        string locale)
    {
        string norm = LanguageMirroringService.NormalizeLocale(locale);
        string promptStatement = norm switch
        {
            LanguageMirroringService.RussianLocale =>
                "Чтобы дать точный разбор, заполните короткую анкету симптомов по кнопке ниже (или ответьте обычным сообщением в чате).",
            LanguageMirroringService.CzechLocale =>
                "Pro přesné vyhodnocení vyplňte prosím krátký dotazník příznaků pomocí tlačítka níže (nebo odpovězte běžnou zprávou v chatu).",
            _ =>
                "To provide an accurate clinical review, please complete the brief symptom form using the button below (or reply directly in chat).",
        };

        Guid claimId = UuidV7.NewUuidV7(_timeProvider.GetUtcNow());
        string baselineProv = ledger.CalculationsByProvenanceId.Keys.First();
        var claim = new ClinicalClaimDto(
            ClaimId: claimId,
            Section: ClinicalAdviceSection.Summary,
            Kind: ClinicalClaimKind.PatientObservation,
            Statement: promptStatement,
            LabObservationIds: [],
            CalculationProvenanceIds: [baselineProv],
            EvidenceChunkIds: []);

        var advice = new GroundedClinicalAdviceDto(
            DetectedLocale: norm,
            EmergencyEscalationTriggered: false,
            EmergencyEscalationBanner: null,
            Claims: [claim],
            ClarifyingQuestions: [],
            DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer(norm, currentAge.IsPediatric));

        var verdict = new EntailmentVerdictDto(
            Decision: VerdictDecision.Allow,
            LocalePurityVerified: true,
            EmergencyHandlingVerified: true,
            PediatricSafetyVerified: true,
            AntiSycophancyVerified: true,
            ClaimVerdicts: [new ClaimVerificationItemDto(claimId, EntailmentOutcome.Entailed, null, null)],
            RevisionDirectives: []);

        return new ClinicalTurnResultDto(
            advice,
            verdict,
            redFlags,
            triage.SelectedSpecialists,
            UsedDeterministicSafeFallback: false,
            VerifierRevisionAttempts: 0,
            PendingIntakeForm: captured,
            CheckpointedTriagePlan: triage);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Resolves enriched prompt across post-intake resume, synchronous intake, or conversational elicitation.")]
    private Task<string> ResolveEnrichedClinicalPromptAsync(
        ClinicalTriagePlanDto triage,
        string scrubbedMessage,
        string detectedLocale,
        IReadOnlySet<string> knownNames,
        IElicitationBridge? elicitationBridge,
        PatientIntakeSubmissionRecord? resolvedIntakeSubmission,
        string? syncIntakeSuffix,
        CancellationToken ct)
    {
        if (resolvedIntakeSubmission is not null)
        {
            return Task.FromResult(AppendIntakePromptSuffix(scrubbedMessage, resolvedIntakeSubmission, _piiScrubber, knownNames));
        }

        if (syncIntakeSuffix is not null)
        {
            return Task.FromResult($"{scrubbedMessage}\n{syncIntakeSuffix}");
        }

        return MaybeCollectClarificationAsync(triage, scrubbedMessage, detectedLocale, knownNames, elicitationBridge, ct);
    }

    private static string AppendIntakePromptSuffix(
        string scrubbedMessage,
        PatientIntakeSubmissionRecord submission,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames) =>
        $"{scrubbedMessage}\n{FormatScrubbedIntakeLine(submission, piiScrubber, knownNames)}";

    private static string FormatScrubbedIntakeLine(
        PatientIntakeSubmissionRecord submission,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames)
    {
        string scrubbedJson = piiScrubber.ScrubJsonPreservingStructure(submission.ValidatedAnswersJson, knownNames);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"[PatientIntakeSubmission {submission.ProvenanceId} ({submission.SourceChannel})]: {scrubbedJson}");
    }

    private static void AppendIntakeSubmissionsLedgerSection(
        StringBuilder sb,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownPatientNames)
    {
        if (ledger.IntakeSubmissionsById.Count == 0)
        {
            return;
        }

        sb.AppendLine("PatientIntakeSubmissions (cite 'intake-<uuid>' in CalculationProvenanceIds STRICTLY for 'patient_observation' claims; 'unanswered' means not answered, NEVER absent/negated):");
        foreach (PatientIntakeSubmissionRecord sub in ledger.IntakeSubmissionsById.Values)
        {
            string scrubbedJson = piiScrubber.ScrubJsonPreservingStructure(sub.ValidatedAnswersJson, knownPatientNames);
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {sub.ProvenanceId} ({sub.SourceChannel}): {scrubbedJson}");
        }
    }
}
