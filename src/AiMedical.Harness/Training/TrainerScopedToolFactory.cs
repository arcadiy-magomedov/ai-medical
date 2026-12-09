using System.Globalization;
using AiMedical.ClinicalEngine.Training;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Observability;
using AiMedical.Harness.Security;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Training;

/// <summary>
/// Constructs closure-pinned <see cref="AIFunction"/> tools over <see cref="ITrainerPatientScope"/>,
/// <see cref="WorkoutFeedbackParser"/>, <see cref="TrainingAnalyticsCalculator"/>, and <see cref="IBiomedicalEvidenceProvider"/>
/// with strictly zero <c>userId</c> or <c>patientId</c> parameters and zero <c>IPatientClinicalScope</c> access.
/// </summary>
public static class TrainerScopedToolFactory
{
    /// <summary>
    /// Builds the closure-pinned tool allowlist for <c>PersonalTrainerCoach</c>.
    /// Note that <see cref="ITrainerPatientScope.SaveTrainingRoutineAsync"/> is intentionally gated behind
    /// <c>PersonalTrainerSafetyGate</c> (<c>OnAgentStop</c>) and never exposed as an unguarded model tool.
    /// </summary>
    /// <param name="context">Patient-pinned trainer tool context.</param>
    /// <returns>An immutable list of closure-pinned <see cref="AIFunction"/> tools.</returns>
    public static IReadOnlyList<AIFunction> CreateCoachTools(TrainerScopedToolContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<AIFunction> tools =
        [
            CreateGetActiveGoalTool(context),
            CreateSetTrainingGoalTool(context),
            CreateLogWorkoutFeedbackTool(context),
            CreateUpdateWorkoutSetTool(context),
            CreateGetDiaryAnalysisTool(context),
            CreateGetMedicalProfileTool(context),
            CreateSearchSportsEvidenceTool(context),
            CreatePresentIntakeFormTool(context),
        ];

        if (context.ConsultationBroker is { } broker && broker.CurrentDepth < broker.MaxDepth)
        {
            tools.Add(CreateConsultSpecialistPersonaTool(context, broker));
        }

        return TelemetryDelegatingAIFunction.WrapAll(tools, context.TimeProvider);
    }

    private static AIFunction CreatePresentIntakeFormTool(TrainerScopedToolContext ctx) =>
        PresentIntakeFormToolBuilder.Create(
            _ =>
            {
                DateTimeOffset nowUtc = ctx.TimeProvider.GetUtcNow();
                ExactClinicalAge age = ExactClinicalAge.FromBirthDate(ctx.Scope.ExecutionScope.DateOfBirth, nowUtc);
                DateOnly todayUtc = DateOnly.FromDateTime(nowUtc.UtcDateTime);
                return Task.FromResult((ctx.TargetLocale, age.IsPediatric, todayUtc));
            },
            ctx.IntakeBudget,
            ctx.MiniAppIntakeBridge);

    private static AIFunction CreateConsultSpecialistPersonaTool(
        TrainerScopedToolContext ctx,
        ISpecialistConsultationBroker broker) =>
        AIFunctionFactory.Create(
            async (string targetPersona, string question, CancellationToken ct) =>
            {
                if (!SpecialistPersonaPromptCatalog.TryParsePersonaAlias(targetPersona, out SpecialistPersonaKind target))
                {
                    return new
                    {
                        Status = "invalid_persona",
                        TargetPersona = string.Empty,
                        Summary = "Supported local specialist personas: general_physician, nutritionist, diabetologist.",
                        Citations = (IReadOnlyList<string>)[],
                    };
                }

                if (target == SpecialistPersonaKind.PersonalTrainer)
                {
                    return new
                    {
                        Status = "self_consultation_blocked",
                        TargetPersona = target.ToString(),
                        Summary = "Personal Trainer cannot recursively consult itself.",
                        Citations = (IReadOnlyList<string>)[],
                    };
                }

                IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
                string scrubbedQuestion = ctx.PiiScrubber.Scrub(question, blocklist);
                SpecialistConsultationRecord record = await broker
                    .ConsultAsync(SpecialistPersonaKind.PersonalTrainer, target, scrubbedQuestion, ct)
                    .ConfigureAwait(false);

                return new
                {
                    Status = "ok",
                    TargetPersona = target.ToString(),
                    Summary = record.VerifiedSummary,
                    record.Citations,
                };
            },
            name: "consult_specialist_persona",
            description: "Consults a local medical or nutrition persona (general_physician, diabetologist, or nutritionist) in-process for safety clearance or fueling guidance.");

    /// <summary>
    /// Deterministically parses natural-language workout feedback (<c>EN</c>/<c>RU</c>/<c>CS</c>), computes exact
    /// <see cref="decimal"/> tonnage and rep-capped Epley/Brzycki <c>e1RM</c> metrics, and persists the session via
    /// <see cref="ITrainerPatientScope.LogWorkoutSessionAsync"/>.
    /// </summary>
    /// <param name="context">Patient-pinned trainer tool context.</param>
    /// <param name="rawWorkoutFeedback">Verbatim natural-language workout log.</param>
    /// <param name="routineId">Optional linked routine UUIDv7.</param>
    /// <param name="durationMinutes">Optional session duration in minutes (<c>1..720</c>).</param>
    /// <param name="sessionRpe">Optional overall session RPE (<c>1..10</c>).</param>
    /// <param name="bodyweightKg">Optional bodyweight in kilograms (<see cref="decimal"/>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A deterministic <see cref="WorkoutLogSummaryDto"/>.</returns>
    public static async Task<WorkoutLogSummaryDto> ParseAndPersistWorkoutAsync(
        TrainerScopedToolContext context,
        string rawWorkoutFeedback,
        Guid? routineId,
        int? durationMinutes,
        int? sessionRpe,
        decimal? bodyweightKg,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(rawWorkoutFeedback);

        IReadOnlySet<string> blocklist = context.ResolvePatientNameBlocklist();
        string scrubbedFeedback = context.PiiScrubber.Scrub(rawWorkoutFeedback, blocklist);
        (IReadOnlyList<LoggedWorkoutSetInputDto> parsedSets, string parserProvenanceId) =
            ParseScrubbedOrRawWorkoutFeedback(rawWorkoutFeedback, scrubbedFeedback);

        DateTimeOffset nowUtc = context.TimeProvider.GetUtcNow();
        ExactClinicalAge currentAge = ExactClinicalAge.FromBirthDate(context.Scope.ExecutionScope.DateOfBirth, nowUtc);

        (List<SetStrengthMetrics> setMetrics, decimal totalTonnage, List<string> provIds) =
            ComputeDeterministicSetAndSessionMetrics(parsedSets, currentAge, parserProvenanceId);

        LogWorkoutSessionRequestDto logRequest = BuildScrubbedLogWorkoutRequest(
            context,
            nowUtc,
            scrubbedFeedback,
            parsedSets,
            routineId,
            durationMinutes,
            sessionRpe,
            bodyweightKg,
            blocklist);

        WorkoutSessionLoggedDto persisted = await context.Scope.LogWorkoutSessionAsync(logRequest, ct).ConfigureAwait(false);
        WorkoutSessionLoggedDto scrubbedPersisted = persisted with
        {
            Sets = persisted.Sets.Select(s => ScrubWorkoutSetRecord(s, context.PiiScrubber, blocklist)).ToList(),
        };
        if (!provIds.Contains(scrubbedPersisted.CalculationProvenanceId, StringComparer.Ordinal))
        {
            provIds.Add(scrubbedPersisted.CalculationProvenanceId);
        }

        decimal? topE1Rm = setMetrics
            .Select(static m => m.ConsensusE1RmKg)
            .Where(static v => v.HasValue)
            .Max();

        var summary = new WorkoutLogSummaryDto(
            LoggedSession: scrubbedPersisted,
            SetMetrics: setMetrics,
            TotalSessionTonnageKg: totalTonnage,
            TopConsensusE1RmKg: topE1Rm,
            CalculationProvenanceIds: provIds,
            LocalizedSummaryMessage: BuildLocalizedWorkoutSummary(context.TargetLocale, parsedSets.Count, totalTonnage, topE1Rm),
            DisclaimerText: SafetyDisclaimers.GetPersonalTrainerDisclaimer(context.TargetLocale, currentAge.IsPediatric));

        context.Ledger.RecordLoggedWorkout(summary);
        return summary;
    }

    private static (IReadOnlyList<LoggedWorkoutSetInputDto> Sets, string ProvenanceId) ParseScrubbedOrRawWorkoutFeedback(
        string rawWorkoutFeedback,
        string scrubbedFeedback)
    {
        CalculationOutcome<IReadOnlyList<LoggedWorkoutSetInputDto>> parsed = WorkoutFeedbackParser.Parse(scrubbedFeedback);
        if (!parsed.IsSuccess || parsed.Value is null || parsed.Value.Count == 0)
        {
            parsed = WorkoutFeedbackParser.Parse(rawWorkoutFeedback);
        }

        if (!parsed.IsSuccess || parsed.Value is null || parsed.Value.Count == 0)
        {
            throw new InvalidOperationException(
                $"WorkoutFeedbackParser rejected input ({parsed.ErrorCode}): {parsed.ErrorMessage}");
        }

        return (parsed.Value, parsed.CalculationProvenanceId);
    }

    private static (List<SetStrengthMetrics> Metrics, decimal SessionTonnage, List<string> ProvenanceIds) ComputeDeterministicSetAndSessionMetrics(
        IReadOnlyList<LoggedWorkoutSetInputDto> sets,
        ExactClinicalAge currentAge,
        string parserProvenanceId)
    {
        var provIds = new List<string> { parserProvenanceId };
        var calcInputs = new List<WorkoutSetCalculationInput>(sets.Count);
        var metrics = new List<SetStrengthMetrics>(sets.Count);

        for (int index = 0; index < sets.Count; index++)
        {
            string tempId = string.Create(CultureInfo.InvariantCulture, $"set-{index + 1}");
            WorkoutSetCalculationInput input = WorkoutSetCalculationInput.FromLoggedSetInput(sets[index], tempId);
            calcInputs.Add(input);

            CalculationOutcome<SetStrengthMetrics> setOutcome = TrainingAnalyticsCalculator.ComputeSetMetrics(input, currentAge);
            if (!setOutcome.IsSuccess || setOutcome.Value is null)
            {
                throw new InvalidOperationException(
                    $"TrainingAnalyticsCalculator rejected workout set ({setOutcome.ErrorCode}): {setOutcome.ErrorMessage}");
            }

            metrics.Add(setOutcome.Value);
            provIds.Add(setOutcome.CalculationProvenanceId);
        }

        CalculationOutcome<decimal> tonnageOutcome = TrainingAnalyticsCalculator.ComputeSessionTonnage(calcInputs);
        provIds.Add(tonnageOutcome.CalculationProvenanceId);
        return (metrics, tonnageOutcome.Value, provIds);
    }

    private static string BuildLocalizedWorkoutSummary(
        string locale,
        int setCount,
        decimal tonnageKg,
        decimal? topE1RmKg)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string tonnageStr = tonnageKg.ToString("F2", CultureInfo.InvariantCulture);
        string? e1RmStr = topE1RmKg?.ToString("F2", CultureInfo.InvariantCulture);

        return normalized switch
        {
            LanguageMirroringService.RussianLocale => e1RmStr is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Тренировка записана: подходов — {setCount}, тоннаж сессии — {tonnageStr} кг, расчётный e1RM — {e1RmStr} кг.")
                : string.Create(CultureInfo.InvariantCulture, $"Тренировка записана: подходов — {setCount}, тоннаж сессии — {tonnageStr} кг."),
            LanguageMirroringService.CzechLocale => e1RmStr is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Trénink uložen: počet sérií — {setCount}, celková tonáž — {tonnageStr} kg, odhadované e1RM — {e1RmStr} kg.")
                : string.Create(CultureInfo.InvariantCulture, $"Trénink uložen: počet sérií — {setCount}, celková tonáž — {tonnageStr} kg."),
            _ => e1RmStr is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Workout logged: {setCount} sets recorded, total session tonnage {tonnageStr} kg, top consensus e1RM {e1RmStr} kg.")
                : string.Create(CultureInfo.InvariantCulture, $"Workout logged: {setCount} sets recorded, total session tonnage {tonnageStr} kg."),
        };
    }

    private static AIFunction CreateGetActiveGoalTool(TrainerScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (CancellationToken ct) =>
            {
                IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
                TrainingGoalDto? goal = await ctx.Scope.GetActiveTrainingGoalAsync(ct).ConfigureAwait(false);
                TrainingGoalDto? scrubbedGoal = goal is null ? null : ScrubTrainingGoal(goal, ctx.PiiScrubber, blocklist);
                ctx.Ledger.RecordActiveGoal(scrubbedGoal);
                return scrubbedGoal;
            },
            name: "get_active_training_goal",
            description: "Reads the bound athlete's active training goal (goal type, weekly frequency, session duration, equipment allowlist).");

    private static AIFunction CreateSetTrainingGoalTool(TrainerScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (TrainingGoalType goalType, string targetSummary, int daysPerWeek, int sessionMinutes, string[]? availableEquipment, decimal? targetWeightKg, CancellationToken ct) =>
            {
                IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
                var req = new SetTrainingGoalRequestDto(
                    GoalType: goalType,
                    TargetSummary: ctx.PiiScrubber.Scrub(targetSummary, blocklist),
                    TargetWeightKg: targetWeightKg,
                    DaysPerWeek: Math.Clamp(daysPerWeek <= 0 ? 3 : daysPerWeek, 1, 7),
                    SessionMinutes: Math.Clamp(sessionMinutes <= 0 ? 60 : sessionMinutes, 15, 240),
                    AvailableEquipment: ScrubStringList(availableEquipment, ctx.PiiScrubber, blocklist),
                    RequestedAtUtc: ctx.TimeProvider.GetUtcNow());

                TrainingGoalDto saved = await ctx.Scope.SetTrainingGoalAsync(req, ct).ConfigureAwait(false);
                TrainingGoalDto scrubbedSaved = ScrubTrainingGoal(saved, ctx.PiiScrubber, blocklist);
                ctx.Ledger.RecordActiveGoal(scrubbedSaved);
                return scrubbedSaved;
            },
            name: "set_training_goal",
            description: "Creates or updates the bound athlete's active training goal (goalType, targetSummary, daysPerWeek, sessionMinutes, availableEquipment, optional targetWeightKg) from natural conversation.");

    private static AIFunction CreateLogWorkoutFeedbackTool(TrainerScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (string rawWorkoutFeedback, Guid? routineId, int? durationMinutes, int? sessionRpe, decimal? bodyweightKg, CancellationToken ct) =>
                ParseAndPersistWorkoutAsync(ctx, rawWorkoutFeedback, routineId, durationMinutes, sessionRpe, bodyweightKg, ct),
            name: "log_workout_feedback",
            description: "Parses natural-language workout feedback (EN/RU/CS), computes exact decimal tonnage and e1RM, and logs the workout session.");

    private static AIFunction CreateUpdateWorkoutSetTool(TrainerScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (Guid workoutSetId, int? reps, decimal? loadKg, int? durationSeconds, decimal? distanceMeters, int? rir, decimal? rpe, bool? painFlag, string? painLocation, int? painSeverity, string? painNotes, CancellationToken ct) =>
            {
                IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
                var req = new UpdateWorkoutSetRequestDto(
                    WorkoutSetId: workoutSetId,
                    Reps: reps,
                    LoadKg: loadKg,
                    DurationSeconds: durationSeconds,
                    DistanceMeters: distanceMeters,
                    Rir: rir,
                    Rpe: rpe,
                    PainFlag: painFlag,
                    PainLocation: painLocation is null ? null : ctx.PiiScrubber.Scrub(painLocation, blocklist),
                    PainSeverity: painSeverity,
                    PainNotes: painNotes is null ? null : ctx.PiiScrubber.Scrub(painNotes, blocklist));

                WorkoutSetUpdatedDto updated = await ctx.Scope.UpdateWorkoutSetAsync(req, ct).ConfigureAwait(false);
                WorkoutSetUpdatedDto scrubbedUpdated = updated with
                {
                    UpdatedSet = ScrubWorkoutSetRecord(updated.UpdatedSet, ctx.PiiScrubber, blocklist),
                };
                ctx.Ledger.RecordUpdatedSet(scrubbedUpdated);
                return scrubbedUpdated;
            },
            name: "update_workout_set",
            description: "Updates an existing workout set's reps, decimal load, effort, or pain annotation and recomputes exact decimal tonnage and e1RM.");

    private static AIFunction CreateGetDiaryAnalysisTool(TrainerScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (int lookbackDays, CancellationToken ct) =>
            {
                IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
                int boundedLookback = Math.Clamp(lookbackDays <= 0 ? 28 : lookbackDays, 7, 180);
                TrainingDiaryAnalysisDto analysis = await ctx.Scope.GetTrainingDiaryAnalysisAsync(boundedLookback, ct).ConfigureAwait(false);
                TrainingDiaryAnalysisDto scrubbedAnalysis = ScrubDiaryAnalysis(analysis, ctx.PiiScrubber, blocklist);
                ctx.Ledger.RecordDiaryAnalysis(scrubbedAnalysis);
                return scrubbedAnalysis;
            },
            name: "get_training_diary_analysis",
            description: "Mandatory pre-prescription step: computes deterministic decimal 7d:28d ACWR, weekly volume-spike flags, progression states, and pain-regression alerts.");

    private static AIFunction CreateGetMedicalProfileTool(TrainerScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (CancellationToken ct) =>
            {
                ReadOnlyMedicalTrainingProfileDto rawProfile = await ctx.Scope.GetReadOnlyMedicalTrainingProfileAsync(ct).ConfigureAwait(false);
                ReadOnlyMedicalTrainingProfileDto scrubbedProfile = ScrubMedicalTrainingProfile(rawProfile, ctx);
                ctx.Ledger.RecordMedicalProfile(scrubbedProfile);
                return scrubbedProfile;
            },
            name: "get_readonly_medical_training_profile",
            description: "Mandatory pre-prescription step: retrieves the read-only clinical, orthopedic injury, medication, biomarker, and youth (<18y) safety profile.");

    private static AIFunction CreateSearchSportsEvidenceTool(TrainerScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string canonicalEnglishQuery, int maxChunks, CancellationToken ct) =>
            {
                IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();
                ExactClinicalAge age = ExactClinicalAge.FromBirthDate(ctx.Scope.ExecutionScope.DateOfBirth, ctx.TimeProvider.GetUtcNow());
                var rawQuery = new BiomedicalEvidenceQuery(
                    CanonicalEnglishQuery: canonicalEnglishQuery,
                    LoincCodes: [],
                    RxCuis: [],
                    IsPediatricContext: age.IsPediatric,
                    MaxChunks: Math.Clamp(maxChunks <= 0 ? 6 : maxChunks, 1, 10));

                BiomedicalEvidenceQuery safeQuery = ctx.PhiFirewall.EnforceAndNormalize(rawQuery, blocklist);
                IReadOnlyList<EvidenceChunk> chunks = await ctx.EvidenceProvider.SearchAsync(safeQuery, ct).ConfigureAwait(false);
                ctx.Ledger.RecordEvidenceChunks(chunks);

                return chunks.Select(static c => new
                {
                    EvidenceChunkId = UuidV7.FormatCanonical(c.ChunkId),
                    EvidenceSourceId = UuidV7.FormatCanonical(c.SourceId),
                    Tier = c.Tier.ToString(),
                    c.Provider,
                    c.CanonicalExternalId,
                    c.Title,
                    c.VerbatimExcerpt,
                }).ToArray();
            },
            name: "search_sports_medicine_evidence",
            description: "Searches ACSM/NSCA/WHO/IOC sports-medicine consensus and peer-reviewed rehabilitation guidelines using PHI-free canonical English queries.");

    internal static TrainingGoalDto ScrubTrainingGoal(
        TrainingGoalDto goal,
        LlmPromptPiiScrubber scrubber,
        IEnumerable<string>? knownPatientNames) =>
        goal with
        {
            TargetSummary = scrubber.Scrub(goal.TargetSummary, knownPatientNames),
            AvailableEquipment = ScrubStringList(goal.AvailableEquipment, scrubber, knownPatientNames),
        };

    private static WorkoutSetRecordDto ScrubWorkoutSetRecord(
        WorkoutSetRecordDto setRecord,
        LlmPromptPiiScrubber scrubber,
        IEnumerable<string>? knownPatientNames) =>
        setRecord with
        {
            ExerciseDisplayName = scrubber.Scrub(setRecord.ExerciseDisplayName, knownPatientNames),
            PainLocation = setRecord.PainLocation is null ? null : scrubber.Scrub(setRecord.PainLocation, knownPatientNames),
            PainNotes = setRecord.PainNotes is null ? null : scrubber.Scrub(setRecord.PainNotes, knownPatientNames),
        };

    internal static TrainingDiaryAnalysisDto ScrubDiaryAnalysis(
        TrainingDiaryAnalysisDto analysis,
        LlmPromptPiiScrubber scrubber,
        IEnumerable<string>? knownPatientNames) =>
        analysis with
        {
            ExerciseProgressions = analysis.ExerciseProgressions
                .Select(p => p with
                {
                    ExerciseDisplayName = scrubber.Scrub(p.ExerciseDisplayName, knownPatientNames),
                    GuardCodes = ScrubStringList(p.GuardCodes, scrubber, knownPatientNames),
                })
                .ToList(),
            PainRegressionAlerts = analysis.PainRegressionAlerts
                .Select(a => a with
                {
                    PainLocation = a.PainLocation is null ? null : scrubber.Scrub(a.PainLocation, knownPatientNames),
                })
                .ToList(),
        };

    private static LogWorkoutSessionRequestDto BuildScrubbedLogWorkoutRequest(
        TrainerScopedToolContext context,
        DateTimeOffset nowUtc,
        string rawWorkoutFeedback,
        IReadOnlyList<LoggedWorkoutSetInputDto> sets,
        Guid? routineId,
        int? durationMinutes,
        int? sessionRpe,
        decimal? bodyweightKg,
        IReadOnlySet<string> blocklist)
    {
        List<LoggedWorkoutSetInputDto> scrubbedSets = sets
            .Select(s => s with
            {
                ExerciseDisplayName = context.PiiScrubber.Scrub(s.ExerciseDisplayName, blocklist),
                PainLocation = s.PainLocation is null ? null : context.PiiScrubber.Scrub(s.PainLocation, blocklist),
                PainNotes = s.PainNotes is null ? null : context.PiiScrubber.Scrub(s.PainNotes, blocklist),
            })
            .ToList();

        return new LogWorkoutSessionRequestDto(
            PerformedAtUtc: nowUtc,
            RawUserFeedback: context.PiiScrubber.Scrub(rawWorkoutFeedback, blocklist),
            Sets: scrubbedSets,
            RoutineId: routineId,
            DurationMinutes: durationMinutes,
            PerceivedReadiness: null,
            SessionRpe: sessionRpe,
            BodyweightKg: bodyweightKg,
            Notes: null);
    }

    internal static ReadOnlyMedicalTrainingProfileDto ScrubMedicalTrainingProfile(
        ReadOnlyMedicalTrainingProfileDto profile,
        TrainerScopedToolContext ctx)
    {
        IReadOnlySet<string> blocklist = ctx.ResolvePatientNameBlocklist();

        PediatricTrainingGuardrailsDto? scrubbedPediatric = profile.PediatricGuardrails is null
            ? null
            : profile.PediatricGuardrails with
            {
                GuardCodes = ScrubStringList(profile.PediatricGuardrails.GuardCodes, ctx.PiiScrubber, blocklist),
            };

        List<OrthopedicConstraintDto> scrubbedInjuries = profile.ActiveInjuriesAndPainHistory
            .Select(i => i with
            {
                ConditionLabel = ctx.PiiScrubber.Scrub(i.ConditionLabel, blocklist),
                AffectedStructures = ScrubStringList(i.AffectedStructures, ctx.PiiScrubber, blocklist),
                ContraindicatedVectorsUnmodified = ScrubStringList(i.ContraindicatedVectorsUnmodified, ctx.PiiScrubber, blocklist),
            })
            .ToList();

        List<ChronicConditionConstraintDto> scrubbedConditions = profile.ChronicConditions
            .Select(c => c with
            {
                ConditionCodeOrLabel = ctx.PiiScrubber.Scrub(c.ConditionCodeOrLabel, blocklist),
                ExercisePrecautionSummary = ctx.PiiScrubber.Scrub(c.ExercisePrecautionSummary, blocklist),
            })
            .ToList();

        List<ExerciseRelevantLabMarkerDto> scrubbedLabs = profile.RelevantLabs
            .Select(l => l with
            {
                AnalyteNameEn = ctx.PiiScrubber.Scrub(l.AnalyteNameEn, blocklist),
                ExerciseImplicationNote = ctx.PiiScrubber.Scrub(l.ExerciseImplicationNote, blocklist),
            })
            .ToList();

        List<MedicationExerciseWarningDto> scrubbedWarnings = profile.ActiveMedicationWarnings
            .Select(w => w with
            {
                SubstanceCanonicalNameEn = ctx.PiiScrubber.Scrub(w.SubstanceCanonicalNameEn, blocklist),
                WarningCode = ctx.PiiScrubber.Scrub(w.WarningCode, blocklist),
                PrecautionDirective = ctx.PiiScrubber.Scrub(w.PrecautionDirective, blocklist),
            })
            .ToList();

        string scrubbedSnapshotJson = ctx.PiiScrubber.ScrubJsonPreservingStructure(profile.CanonicalSnapshotJson, blocklist);

        return profile with
        {
            PediatricGuardrails = scrubbedPediatric,
            ActiveInjuriesAndPainHistory = scrubbedInjuries,
            ChronicConditions = scrubbedConditions,
            RelevantLabs = scrubbedLabs,
            ActiveMedicationWarnings = scrubbedWarnings,
            CanonicalSnapshotJson = scrubbedSnapshotJson,
        };
    }

    private static List<string> ScrubStringList(
        IReadOnlyList<string>? items,
        LlmPromptPiiScrubber scrubber,
        IEnumerable<string>? knownPatientNames) =>
        items is null or { Count: 0 }
            ? []
            : items.Select(item => scrubber.Scrub(item, knownPatientNames)).ToList();
}
