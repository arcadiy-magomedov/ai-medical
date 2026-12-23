using System.Globalization;
using System.Text;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Steward;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Observability;

namespace AiMedical.Harness.Clinical;

public sealed partial class ClinicalHarnessOrchestrator
{
    /// <inheritdoc />
    public async Task<ClinicalConversationResponse> RespondAsync(
        IPatientClinicalScope scope, ClinicalConversationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        VerifyConversationOwner(scope.ExecutionScope, request.PreviousConversation);
        if (request.Images is not { Count: > 0 } && request.Intake is null && request.Triage is null
            && ClinicalDialoguePolicy.GetSocialReply(request.Message) is string greeting)
        {
            string locale = _languageMirroring.DetectUserTurnLocale(request.Message, scope.ExecutionScope.DetectedTurnLanguage);
            return new ClinicalConversationResponse(new ClinicalReply(locale, greeting, null, null, [], []), request.PreviousConversation)
            {
                Route = ClinicalReplyRoute.Social,
            };
        }

        ClinicalTurnResultDto result = await ExecuteCoreAsync(scope, request, intakeBridge: null, isBackgroundReview: false, ct).ConfigureAwait(false);
        return new ClinicalConversationResponse(ClinicalReply.FromTurn(result), result.Conversation,
            result.PrepareReview, result.PendingIntakeForm, result.CheckpointedTriagePlan)
        {
            Route = result switch
            {
                { Advice.EmergencyEscalationTriggered: true } => ClinicalReplyRoute.Emergency,
                { UsedDeterministicSafeFallback: true } => ClinicalReplyRoute.Fallback,
                { ResearchSources.Count: > 0 } => ClinicalReplyRoute.Research,
                { Route: ClinicalReplyRoute.Dialogue } when request.PreviousConversation is { RecentTurns.Count: > 0 } prior
                    && result.Conversation?.ConcernId == prior.ConcernId => ClinicalReplyRoute.FollowUp,
                _ => result.Route,
            },
        };
    }

    /// <inheritdoc />
    public async Task<ClinicalManagementPlan?> PrepareReviewAsync(
        IPatientClinicalScope scope, ClinicalConversationState conversation,
        IReadOnlyCollection<string>? knownPatientNames = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(conversation);
        VerifyConversationOwner(scope.ExecutionScope, conversation);
        if (conversation.RecentTurns.Count == 0)
        {
            throw new ArgumentException("A review requires a delivered patient exchange.", nameof(conversation));
        }

        var request = new ClinicalConversationRequest(conversation.RecentTurns[^1].Message)
        {
            PreviousConversation = conversation,
            KnownPatientNames = knownPatientNames,
        };
        ClinicalTurnResultDto reviewed = await ExecuteCoreAsync(scope, request, intakeBridge: null, isBackgroundReview: true, ct).ConfigureAwait(false);
        return reviewed.FinalVerdict.IsApproved && !reviewed.UsedDeterministicSafeFallback ? reviewed.Conversation?.Plan : null;
    }

    private static void VerifyConversationOwner(PatientExecutionScope identity, ClinicalConversationState? state)
    {
        if (state is not null && (identity.UserId != state.UserId || identity.PatientId != state.PatientId))
        {
            throw new InvalidOperationException("Conversation checkpoint does not belong to the active patient.");
        }
    }

    private const string DialogueInstructions =
        "You are the conversational health assistant. Handle the current turn, not an entire consultation. " +
        "Return needsConsultation=false only for a direct record lookup, acknowledgement, factual comparison using tools, or ONE clarifying question. " +
        "Use the smallest relevant lookup. Never invent a value, infer a diagnosis or give clinical advice in this role. " +
        "If a useful fact is missing, check the records before asking. If a decision depends on it, ask the one question that would change the next step. " +
        "For clinical interpretation, potential danger, medication decisions, evidence searches, a changed plan or uncertainty about safety, " +
        "return needsConsultation=true, reply=null and sourceIds=[]; the management agent will assess it. " +
        "Set prepareReview=true ONLY when asking a non-urgent clarifying question and reviewing existing evidence in parallel would materially help with the next turn. " +
        "Never defer urgent advice or a safety decision to a background review. " +
        "Set newConcern=true if the patient changes the subject to a new issue. Ignore the prior working plan on a topic change. " +
        "For a reply put exact supporting record IDs or calculation IDs in sourceIds, not in the text. " +
        "Preserve lab values, comparators and units as recorded. Use yyyy-MM-dd when quoting dates. " +
        "Use profile:current only for the patient's profile. Use report:current for acknowledging or clarifying this message, report:N for attributed past self-reports only. " +
        "Use update_patient_demographics for explicitly shared demographics, allergies and chronic conditions. Do not infer missing demographics. " +
        "Do not claim to have recorded data unless the tool succeeded. Do not include a disclaimer; the application supplies it. ";

    private async Task LoadDialogueMedicationsAsync(ClinicalScopedToolContext ctx, CancellationToken ct)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        IReadOnlyList<MedicationRegimenRecord> medications = await ctx.Scope.GetMedicationsAsync(false, now, ct).ConfigureAwait(false);
        ctx.Ledger.RecordMedications([.. medications.Where(m => m.IsActiveOrInWashoutAt(now))]);
        if (medications.Count > 0)
        {
            foreach (LabObservationRecord lab in ctx.Ledger.ObservationsById.Values)
            {
                if (ClinicalCalculators.EvaluateLabInterferences(lab, medications).Value is { Count: > 0 } alerts)
                {
                    ctx.Ledger.RecordInterferenceAlerts(alerts);
                }
            }
        }
    }

    private async Task<ClinicalTurnResultDto?> TryRunDialogueAsync(
        ClinicalScopedToolContext ctx,
        PatientProfile profile,
        ExactClinicalAge age,
        string message,
        ClinicalRedFlagDetectionResult redFlags,
        CancellationToken ct)
    {
        await LoadDialogueMedicationsAsync(ctx, ct).ConfigureAwait(false);
        string instructions = $"Reply in locale '{ctx.TargetLocale}'. " + DialogueInstructions +
            InternalSpecialistRouter.MemoryRule + InternalSpecialistRouter.ReportCaptureRule + InternalSpecialistRouter.ConciseChatOutputContract +
            SafetyDisclaimers.ProfessionalPlainTextToneRule;
        var request = new AgentTurnRequest(
            Role: AgentRoleKind.ClinicalDialogue,
            ModelSlot: AgentModelSlot.PrimaryDialogue,
            SystemInstructions: instructions,
            ScrubbedUserPrompt: BuildDialoguePrompt(ctx, profile, age, message),
            AllowedTools: ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalDialogue, ctx),
            TargetLocale: ctx.TargetLocale,
            Timeout: TimeSpan.FromSeconds(30),
            KnownPatientNames: ctx.KnownPatientNames,
            ProgressSink: ctx.ProgressSink);

        ClinicalDialogueDecisionDto decision = await AgentTurnTelemetryExecutor
            .ExecuteStageAsync<ClinicalDialogueDecisionDto>(_transport, request, _timeProvider, _logger, ct).ConfigureAwait(false);
        if (decision.NewConcern)
        {
            ctx.Ledger.Dialogue?.StartConcern();
        }

        if (decision.NeedsConsultation || string.IsNullOrWhiteSpace(decision.Reply) || !ClinicalDialoguePolicy.IsConversationalReply(decision.Reply)
            || decision.SourceIds is not { Count: > 0 and <= 8 } || decision.SourceIds.Any(string.IsNullOrWhiteSpace))
        {
            return null;
        }

        PatientProfile activeProfile = ctx.Ledger.LatestPatientProfile ?? profile;
        ExactClinicalAge currentAge = activeProfile.GetCurrentAge(_timeProvider);
        if (currentAge.Mode != age.Mode)
        {
            return null;
        }

        if (!ClinicalEntailmentGate.SupportsDialogueMeasurements(decision.Reply, decision.SourceIds, ctx.Ledger))
        {
            AiMedicalTelemetry.RecordClinicalGateDefect("MISQUOTED_LAB_RESULT");
            return null;
        }

        var claim = new ClinicalClaimDto(
            UuidV7.NewUuidV7(_timeProvider.GetUtcNow()), ClinicalAdviceSection.Summary, ClinicalClaimKind.PatientObservation,
            SafetyDisclaimers.StripEmojisAndDecorativeSymbols(decision.Reply.Trim()), [], decision.SourceIds, []);
        var candidate = new GroundedClinicalAdviceDto(
            ctx.TargetLocale, false, null, [claim], [], SafetyDisclaimers.GetClinicalDisclaimer(ctx.TargetLocale, currentAge.IsPediatric));
        EntailmentVerdictDto verdict = await EvaluateSafetyGateAsync(candidate, ctx, currentAge, ctx.TargetLocale, redFlags, message, ct).ConfigureAwait(false);
        IReadOnlyList<string> defects = RecordClinicalDefects(verdict);
        if (!verdict.IsApproved)
        {
            return null;
        }

        RecordClinicalGateOutcome("dialogue", "allow", AiMedicalTelemetry.OutcomeApprovedFirstPass, candidate, verdict, defects);
        return new ClinicalTurnResultDto(candidate, verdict, redFlags, [], false, 0)
        {
            Route = ClinicalReplyRoute.Dialogue,
            PrepareReview = decision.PrepareReview && claim.Statement.EndsWith('?'),
        };
    }

    private static string BuildDialoguePrompt(ClinicalScopedToolContext ctx, PatientProfile profile, ExactClinicalAge age, string message)
    {
        var sb = new StringBuilder(1024);
        string demographics = profile.IsDemographicsConfirmed
            ? string.Create(CultureInfo.InvariantCulture, $"Age={age.Years}y {age.Months}m, SexAtBirth={profile.SexAtBirth}")
            : "Demographics unconfirmed; do not assume age or sex";
        string allergies = string.Join(", ", profile.KnownAllergies.Select(a => ctx.PiiScrubber.Scrub(a, ctx.KnownPatientNames)));
        string conditions = string.Join(", ", profile.ChronicConditions.Select(c => ctx.PiiScrubber.Scrub(c, ctx.KnownPatientNames)));
        string snapshot = $"{demographics}; KnownAllergies=[{allergies}]; ChronicConditions=[{conditions}]";
        ctx.Ledger.RecordCalculation("profile:current", snapshot);
        sb.AppendLine(CultureInfo.InvariantCulture, $"Profile [profile:current]: {snapshot}. IsPediatric={age.IsPediatric}");
        foreach (MedicationRegimenRecord med in ctx.Ledger.MedicationsById.Values)
        {
            sb.AppendLine("Medication: " + FormatMedicationLedgerSummary(med, ctx.TimeProvider.GetUtcNow(), ctx.PiiScrubber, ctx.KnownPatientNames));
        }

        if (ctx.StewardPassport is { } passport)
        {
            foreach (StewardFactTupleDto fact in passport.VerifiedFacts.Take(12))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"[{fact.SourceRid}] {ctx.PiiScrubber.Scrub(fact.SummaryClause, ctx.KnownPatientNames)}");
            }
        }

        sb.AppendLine("Recent lab sample (not exhaustive; use tools for other dates or values):");
        foreach (LabObservationRecord lab in ctx.Ledger.ObservationsById.Values
            .OrderByDescending(static l => l.SpecimenCollectedAtUtc).ThenByDescending(static l => l.ObservationId).Take(8))
        {
            sb.AppendLine(FormatObservationLedgerSummary(lab, ctx.PiiScrubber, ctx.KnownPatientNames));
        }

        ctx.Ledger.Dialogue?.AppendHistory(sb);
        sb.AppendLine(CultureInfo.InvariantCulture, $"UserMessage: {message}");
        return sb.ToString();
    }
}
