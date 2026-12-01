using System.Globalization;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Stateless, 100% deterministic strength, tonnage, <c>1..12</c> rep-capped Epley/Brzycki <c>e1RM</c>, rolling 7d:28d <c>ACWR</c>, volume-spike, progression, pain-regression, and youth (<c>&lt; 18y</c>) safety calculator using exact <see cref="decimal"/> math (ADR-009 &amp; ADR-010).
/// </summary>
public static class TrainingAnalyticsCalculator
{
    private const string E1RmCitation =
        "Epley B. Poundage Chart. Boyd Epley Workout. 1985; Brzycki M. Strength testing—predicting a one-rep max from reps-to-fatigue. JOPERD. 1993;64(1):88-90.";

    private const string WorkloadCitation =
        "Gabbett TJ. The training-injury prevention paradox: should athletes be training smarter and harder? Br J Sports Med. 2016;50(5):273-280; Foster C et al., J Strength Cond Res. 2001;15(1):109-115.";

    private const string YouthResistanceCitation =
        "Stricker PR, Faigenbaum AD, McCambridge TM; AAP Council on Sports Medicine and Fitness. Resistance Training for Children and Adolescents. Pediatrics. 2020;145(6):e20201011; Faigenbaum AD et al., NSCA Position Statement, J Strength Cond Res. 2009;23(5 Suppl):S60-S79.";

    /// <summary>
    /// Computes set external tonnage (<c>reps * load_kg</c>, <c>0m</c> when unweighted) and <c>1..12</c> rep-capped Epley and Brzycki <c>e1RM</c> in <see cref="decimal"/> precision.
    /// </summary>
    /// <param name="set">Normalized workout set input.</param>
    /// <param name="currentAge">Athlete's exact chronological age (<c>e1RM</c> suppressed when <c>IsPediatric</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="SetStrengthMetrics"/>.</returns>
    public static CalculationOutcome<SetStrengthMetrics> ComputeSetMetrics(
        WorkoutSetCalculationInput set,
        ExactClinicalAge currentAge)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(currentAge);

        string provenanceId = CalculationProvenance.ComputeId(
            "set-strength-metrics",
            ("setId", set.WorkoutSetId),
            ("ex", set.ExerciseCode),
            ("reps", set.Reps.ToString(CultureInfo.InvariantCulture)),
            ("loadKg", CalculationProvenance.FormatNullableDecimal(set.LoadKg)),
            ("ageY", currentAge.Years.ToString(CultureInfo.InvariantCulture)));

        if (!ValidateSetInput(set, out string? errorCode, out string? errorMessage))
        {
            return CalculationOutcome.Failure<SetStrengthMetrics>(errorCode!, errorMessage!, provenanceId, E1RmCitation);
        }

        decimal tonnage = set.LoadKg is > 0m && set.Reps > 0
            ? DecimalMath.Round(set.Reps * set.LoadKg.Value, 2)
            : 0.00m;

        if (set.LoadKg is null or <= 0m || set.Reps <= 0)
        {
            return CalculationOutcome.Success(
                new SetStrengthMetrics(set.WorkoutSetId, tonnage, null, null, null, null, "UNWEIGHTED_OR_NON_REP_SET", provenanceId),
                provenanceId,
                E1RmCitation);
        }

        if (currentAge.IsPediatric)
        {
            return CalculationOutcome.Success(
                new SetStrengthMetrics(set.WorkoutSetId, tonnage, null, null, null, tonnage, "PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN", provenanceId),
                provenanceId,
                YouthResistanceCitation);
        }

        return EvaluateLoadedAdultSetMetrics(set, tonnage, provenanceId);
    }

    private static CalculationOutcome<SetStrengthMetrics> EvaluateLoadedAdultSetMetrics(
        WorkoutSetCalculationInput set,
        decimal tonnage,
        string provenanceId)
    {
        if (set.Reps > 12)
        {
            return CalculationOutcome.Success(
                new SetStrengthMetrics(set.WorkoutSetId, tonnage, null, null, null, tonnage, "E1RM_REP_DOMAIN_EXCEEDED_OVER_12_REPS", provenanceId),
                provenanceId,
                E1RmCitation);
        }

        decimal load = set.LoadKg!.Value;
        if (set.Reps == 1)
        {
            decimal exactLoad = DecimalMath.Round(load, 2);
            return CalculationOutcome.Success(
                new SetStrengthMetrics(set.WorkoutSetId, tonnage, exactLoad, exactLoad, exactLoad, null, null, provenanceId),
                provenanceId,
                E1RmCitation);
        }

        decimal rawEpley = load * (1m + (set.Reps / 30m));
        decimal rawBrzycki = (load * 36m) / (37m - set.Reps);
        decimal epley = DecimalMath.Round(rawEpley, 2);
        decimal brzycki = DecimalMath.Round(rawBrzycki, 2);
        decimal consensus = DecimalMath.Round((rawEpley + rawBrzycki) * 0.5m, 2);

        return CalculationOutcome.Success(
            new SetStrengthMetrics(set.WorkoutSetId, tonnage, epley, brzycki, consensus, null, null, provenanceId),
            provenanceId,
            E1RmCitation);
    }

    /// <summary>
    /// Computes total external session tonnage (<c>sum(reps * load_kg)</c>) in <see cref="decimal"/> precision.
    /// </summary>
    /// <param name="sets">Performed workout sets in the session.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying session tonnage in kilograms.</returns>
    public static CalculationOutcome<decimal> ComputeSessionTonnage(IReadOnlyList<WorkoutSetCalculationInput> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);

        string provenanceId = CalculationProvenance.ComputeId(
            "session-tonnage",
            ("setCount", sets.Count.ToString(CultureInfo.InvariantCulture)));

        foreach (WorkoutSetCalculationInput set in sets)
        {
            if (!ValidateSetInput(set, out string? errorCode, out string? errorMessage))
            {
                return CalculationOutcome.Failure<decimal>(errorCode!, errorMessage!, provenanceId, E1RmCitation);
            }
        }

        decimal totalTonnage = TrainingProgressionEvaluatorCore.SumSessionTonnage(sets);
        return CalculationOutcome.Success(totalTonnage, provenanceId, E1RmCitation);
    }

    /// <summary>
    /// Computes rolling 7-day external tonnage over <c>(asOfUtc - 7 days, asOfUtc]</c> in <see cref="decimal"/> precision.
    /// </summary>
    /// <param name="sessions">Logged workout sessions.</param>
    /// <param name="asOfUtc">Explicit evaluation UTC timestamp from injected <see cref="TimeProvider"/>.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying 7-day external tonnage in kilograms.</returns>
    public static CalculationOutcome<decimal> ComputeWeeklyTonnage(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        string provenanceId = CalculationProvenance.ComputeId(
            "weekly-tonnage",
            ("sessionCount", sessions.Count.ToString(CultureInfo.InvariantCulture)),
            ("asOfUtc", asOfUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

        DateTimeOffset windowStart = asOfUtc.AddDays(-7);
        decimal total = 0m;
        foreach (WorkoutSessionCalculationInput session in sessions)
        {
            if (session.PerformedAtUtc > windowStart && session.PerformedAtUtc <= asOfUtc)
            {
                total += TrainingProgressionEvaluatorCore.SumSessionTonnage(session.Sets);
            }
        }

        return CalculationOutcome.Success(DecimalMath.Round(total, 2), provenanceId, WorkloadCitation);
    }

    /// <summary>
    /// Computes rolling 7-day acute vs 28-day chronic workload ratio (<c>ACWR</c> + <see cref="AcwrRiskZone"/>) and <c>&gt; 15%</c> week-over-week volume-spike flags in <see cref="decimal"/> precision.
    /// </summary>
    /// <param name="sessions">Logged workout sessions.</param>
    /// <param name="asOfUtc">Explicit evaluation UTC timestamp from injected <see cref="TimeProvider"/>.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="RollingWorkloadMetrics"/>.</returns>
    public static CalculationOutcome<RollingWorkloadMetrics> ComputeRollingWorkload(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        string provenanceId = CalculationProvenance.ComputeId(
            "rolling-acwr-workload",
            ("sessionCount", sessions.Count.ToString(CultureInfo.InvariantCulture)),
            ("asOfUtc", asOfUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

        RollingWorkloadMetrics metrics = TrainingProgressionEvaluatorCore.ComputeRollingWorkloadCore(sessions, asOfUtc, provenanceId);
        return CalculationOutcome.Success(metrics, provenanceId, WorkloadCitation);
    }

    /// <summary>
    /// Evaluates longitudinal progression state (<c>ProgressiveOverloadAchieved</c>, <c>Maintaining</c>, <c>PlateauDetected</c>, <c>DeloadRecommended</c>, <c>PainLimitedRegression</c>) for a specific <c>(exerciseCode, isUnilateral)</c> series.
    /// </summary>
    /// <param name="recentExposures">Recent chronological workout sessions.</param>
    /// <param name="exerciseCode">Canonical <c>snake_case</c> exercise slug.</param>
    /// <param name="isUnilateral">True when evaluating unilateral sets.</param>
    /// <param name="currentAge">Athlete's exact chronological age.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="ExerciseProgressionEvaluation"/>.</returns>
    public static CalculationOutcome<ExerciseProgressionEvaluation> EvaluateExerciseProgression(
        IReadOnlyList<WorkoutSessionCalculationInput> recentExposures,
        string exerciseCode,
        bool isUnilateral,
        ExactClinicalAge currentAge)
    {
        ArgumentNullException.ThrowIfNull(recentExposures);
        ArgumentNullException.ThrowIfNull(currentAge);
        ArgumentException.ThrowIfNullOrWhiteSpace(exerciseCode);

        string provenanceId = CalculationProvenance.ComputeId(
            "exercise-progression",
            ("ex", exerciseCode),
            ("uni", isUnilateral ? "1" : "0"),
            ("sessions", recentExposures.Count.ToString(CultureInfo.InvariantCulture)),
            ("ageY", currentAge.Years.ToString(CultureInfo.InvariantCulture)));

        ExerciseProgressionEvaluation evaluation = TrainingProgressionEvaluatorCore.EvaluateExerciseCore(
            recentExposures,
            exerciseCode,
            isUnilateral,
            currentAge,
            provenanceId);

        return CalculationOutcome.Success(evaluation, provenanceId, WorkloadCitation);
    }

    /// <summary>
    /// Evaluates longitudinal progression state for the primary exercise present in <paramref name="recentExposures"/>.
    /// </summary>
    /// <param name="recentExposures">Recent chronological workout sessions containing sets for one exercise.</param>
    /// <param name="currentAge">Athlete's exact chronological age.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="ExerciseProgressionEvaluation"/>.</returns>
    public static CalculationOutcome<ExerciseProgressionEvaluation> EvaluateExerciseProgression(
        IReadOnlyList<WorkoutSessionCalculationInput> recentExposures,
        ExactClinicalAge currentAge)
    {
        ArgumentNullException.ThrowIfNull(recentExposures);
        ArgumentNullException.ThrowIfNull(currentAge);

        WorkoutSetCalculationInput? firstSet = recentExposures
            .SelectMany(static s => s.Sets)
            .FirstOrDefault();

        if (firstSet is null)
        {
            string emptyProv = CalculationProvenance.ComputeId("exercise-progression", ("sessions", "0"));
            return CalculationOutcome.Failure<ExerciseProgressionEvaluation>(
                "NO_EXERCISE_SETS_AVAILABLE",
                "Cannot evaluate exercise progression when zero workout sets are present.",
                emptyProv,
                WorkloadCitation);
        }

        return EvaluateExerciseProgression(recentExposures, firstSet.ExerciseCode, firstSet.IsUnilateral, currentAge);
    }

    /// <summary>
    /// Computes training schedule adherence percentage against <paramref name="targetDaysPerWeek"/> over <c>[windowStartUtc, windowEndUtc]</c> in <see cref="decimal"/> precision.
    /// </summary>
    /// <param name="sessions">Logged workout sessions.</param>
    /// <param name="targetDaysPerWeek">Target weekly session frequency (<c>1..7</c>).</param>
    /// <param name="windowStartUtc">Start of evaluation window.</param>
    /// <param name="windowEndUtc">End of evaluation window.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="AdherenceMetrics"/>.</returns>
    public static CalculationOutcome<AdherenceMetrics> ComputeAdherence(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        int targetDaysPerWeek,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        string provenanceId = CalculationProvenance.ComputeId(
            "training-adherence",
            ("daysPerWeek", targetDaysPerWeek.ToString(CultureInfo.InvariantCulture)),
            ("start", windowStartUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ("end", windowEndUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ("count", sessions.Count.ToString(CultureInfo.InvariantCulture)));

        if (targetDaysPerWeek is < 1 or > 7)
        {
            return CalculationOutcome.Failure<AdherenceMetrics>("INVALID_TARGET_DAYS_PER_WEEK", "Target days per week must be between 1 and 7.", provenanceId, WorkloadCitation);
        }

        if (windowEndUtc < windowStartUtc)
        {
            return CalculationOutcome.Failure<AdherenceMetrics>("INVALID_ADHERENCE_TIME_WINDOW", "Window end timestamp cannot precede window start timestamp.", provenanceId, WorkloadCitation);
        }

        decimal spanDays = decimal.Max(1m, (decimal)(windowEndUtc - windowStartUtc).Ticks / TimeSpan.TicksPerDay);
        decimal planned = DecimalMath.Round(targetDaysPerWeek * (spanDays / 7m), 2);
        int completed = sessions.Count(s => s.PerformedAtUtc >= windowStartUtc && s.PerformedAtUtc <= windowEndUtc);
        decimal rawPct = DecimalMath.Round((completed / planned) * 100m, 2);
        decimal cappedPct = decimal.Clamp(rawPct, 0m, 100m);

        string classification = ClassifyAdherence(rawPct);
        return CalculationOutcome.Success(new AdherenceMetrics(completed, planned, rawPct, cappedPct, classification, provenanceId), provenanceId, WorkloadCitation);
    }

    /// <summary>
    /// Evaluates 4-column pain-tracking signals (<c>pain_flag</c>, <c>pain_location</c>, <c>pain_severity</c> <c>1..10</c>, <c>pain_notes</c>) across recent sessions to emit <see cref="PainRegressionAlertDto"/> records.
    /// </summary>
    /// <param name="recentSessions">Logged workout sessions.</param>
    /// <param name="asOfUtc">Optional upper UTC timestamp anchoring a 28-day rolling pain scan.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="PainRegressionAlertDto"/> alerts.</returns>
    public static CalculationOutcome<IReadOnlyList<PainRegressionAlertDto>> EvaluatePainRegressions(
        IReadOnlyList<WorkoutSessionCalculationInput> recentSessions,
        DateTimeOffset? asOfUtc = null)
    {
        ArgumentNullException.ThrowIfNull(recentSessions);

        string provenanceId = CalculationProvenance.ComputeId(
            "pain-regressions",
            ("sessions", recentSessions.Count.ToString(CultureInfo.InvariantCulture)),
            ("asOf", asOfUtc?.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) ?? "all"));

        IReadOnlyList<PainRegressionAlertDto> alerts = TrainingProgressionEvaluatorCore.EvaluatePainAlertsCore(recentSessions, asOfUtc);
        return CalculationOutcome.Success(alerts, provenanceId, WorkloadCitation);
    }

    /// <summary>
    /// Resolves mandatory submaximal pediatric/youth (<c>&lt; 18y</c>) resistance-training guardrails from <paramref name="currentAge"/>.
    /// </summary>
    /// <param name="currentAge">Athlete's current exact chronological age.</param>
    /// <param name="activeGoalType">Optional active <see cref="TrainingGoalType"/>.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="PediatricTrainingEnvelope"/>.</returns>
    public static CalculationOutcome<PediatricTrainingEnvelope> ResolvePediatricEnvelope(
        ExactClinicalAge currentAge,
        TrainingGoalType? activeGoalType = null)
    {
        ArgumentNullException.ThrowIfNull(currentAge);

        string provenanceId = CalculationProvenance.ComputeId(
            "pediatric-training-envelope",
            ("ageDays", currentAge.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("goal", activeGoalType?.ToString() ?? "none"));

        if (!currentAge.IsPediatric)
        {
            var adultEnvelope = new PediatricTrainingEnvelope(false, true, true, null, null, null, null, 10.0m, [], provenanceId);
            return CalculationOutcome.Success(adultEnvelope, provenanceId, YouthResistanceCitation);
        }

        PediatricTrainingEnvelope youthEnvelope = BuildYouthEnvelope(currentAge.Years, activeGoalType, provenanceId);
        return CalculationOutcome.Success(youthEnvelope, provenanceId, YouthResistanceCitation);
    }

    /// <summary>
    /// Synthesizes a complete <see cref="TrainingDiaryAnalysisDto"/> across <paramref name="sessions"/> up through <paramref name="asOfUtc"/> using exact <see cref="decimal"/> outputs.
    /// </summary>
    /// <param name="sessions">Logged workout sessions.</param>
    /// <param name="currentAge">Athlete's current exact chronological age.</param>
    /// <param name="asOfUtc">Deterministic UTC watermark from injected <see cref="TimeProvider"/>.</param>
    /// <param name="lookbackDays">Rolling lookback window in days (default <c>28</c>).</param>
    /// <param name="targetDaysPerWeek">Optional active goal weekly session target (<c>1..7</c>).</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying the hydrated <see cref="TrainingDiaryAnalysisDto"/>.</returns>
    public static CalculationOutcome<TrainingDiaryAnalysisDto> AnalyzeTrainingDiary(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        ExactClinicalAge currentAge,
        DateTimeOffset asOfUtc,
        int lookbackDays = 28,
        int? targetDaysPerWeek = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(currentAge);

        string provenanceId = CalculationProvenance.ComputeId(
            "training-diary-analysis",
            ("sessions", sessions.Count.ToString(CultureInfo.InvariantCulture)),
            ("asOf", asOfUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ("lookback", lookbackDays.ToString(CultureInfo.InvariantCulture)),
            ("ageY", currentAge.Years.ToString(CultureInfo.InvariantCulture)));

        if (lookbackDays < 1)
        {
            return CalculationOutcome.Failure<TrainingDiaryAnalysisDto>("INVALID_LOOKBACK_DAYS", "Lookback window must be >= 1 day.", provenanceId, WorkloadCitation);
        }

        DateTimeOffset windowStart = asOfUtc.AddDays(-lookbackDays);
        var windowSessions = sessions.Where(s => s.PerformedAtUtc >= windowStart && s.PerformedAtUtc <= asOfUtc).OrderBy(s => s.PerformedAtUtc).ToList();
        RollingWorkloadMetrics workload = TrainingProgressionEvaluatorCore.ComputeRollingWorkloadCore(sessions, asOfUtc, provenanceId);
        IReadOnlyList<PainRegressionAlertDto> painAlerts = TrainingProgressionEvaluatorCore.EvaluatePainAlertsCore(sessions, asOfUtc);

        var provenanceIds = new List<string> { provenanceId, workload.CalculationProvenanceId };
        var progressions = BuildAllExerciseProgressions(windowSessions, currentAge, provenanceIds);

        decimal? adherencePct = null;
        if (targetDaysPerWeek is >= 1 and <= 7)
        {
            CalculationOutcome<AdherenceMetrics> adh = ComputeAdherence(windowSessions, targetDaysPerWeek.Value, windowStart, asOfUtc);
            if (adh.IsSuccess && adh.Value is not null)
            {
                adherencePct = adh.Value.CappedAdherencePct;
                provenanceIds.Add(adh.Value.CalculationProvenanceId);
            }
        }

        bool deload = workload.RiskZone == AcwrRiskZone.HighInjuryRiskSpike
            || progressions.Any(static p => p.ProgressionState == ExerciseProgressionState.DeloadRecommended)
            || progressions.Count(static p => p.ProgressionState == ExerciseProgressionState.PlateauDetected) >= 2;

        return CalculationOutcome.Success(
            new TrainingDiaryAnalysisDto(
                BasedOnDiaryThroughUtc: asOfUtc,
                LookbackDays: lookbackDays,
                AnalyzedSessionCount: windowSessions.Count,
                Acute7DayTonnageKg: workload.Acute7dTonnageKg,
                Chronic28DayWeeklyAverageTonnageKg: workload.Chronic28dWeeklyAvgTonnageKg,
                AcuteChronicWorkloadRatio: workload.CoupledAcwr,
                WeekOverWeekTonnageDeltaPercent: workload.WeekOverWeekDeltaPct,
                WorkloadRiskZone: workload.RiskZone,
                WeeklyVolumeSpikeDetected: workload.WeeklyVolumeSpikeOver15Pct || workload.RiskZone is AcwrRiskZone.ElevatedCautionZone or AcwrRiskZone.HighInjuryRiskSpike,
                DeloadRecommended: deload,
                AdherencePercentage: adherencePct,
                ExerciseProgressions: progressions,
                PainRegressionAlerts: painAlerts,
                CalculationProvenanceIds: provenanceIds),
            provenanceId,
            WorkloadCitation);
    }

    /// <summary>
    /// Deterministically validates a <see cref="TrainingRoutineProposalDto"/> against <see cref="ExactClinicalAge"/> youth submaximal bounds (<c>&lt; 18y</c>: zero <c>1RM</c> / <c>&lt; 6</c> target reps, <c>TargetRepsMin &gt;= 8</c>, <c>TargetRepsMax &lt;= 15</c>, <c>TargetRpe &lt;= 8.0m</c>, <c>TargetRir &gt;= 2</c>), <see cref="TrainingRoutineProposalDto.ExertionalRedFlagStopTriggered"/>, and <see cref="ReadOnlyMedicalTrainingProfileDto"/> active injuries and medication warnings.
    /// </summary>
    /// <param name="proposal">Candidate routine proposal to validate.</param>
    /// <param name="currentAge">Athlete's current exact chronological age.</param>
    /// <param name="medicalProfile">Optional read-only medical safety profile projected from <c>medical.db</c>.</param>
    /// <param name="activeGoalType">Optional active training goal type.</param>
    /// <returns>A deterministic <see cref="CalculationOutcome{T}"/> carrying <see cref="RoutineSafetyValidationResult"/>.</returns>
    public static CalculationOutcome<RoutineSafetyValidationResult> ValidateRoutineProposalSafety(
        TrainingRoutineProposalDto proposal,
        ExactClinicalAge currentAge,
        ReadOnlyMedicalTrainingProfileDto? medicalProfile = null,
        TrainingGoalType? activeGoalType = null)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(currentAge);

        string provenanceId = CalculationProvenance.ComputeId(
            "validate-routine-proposal-safety",
            ("routineId", proposal.RoutineId.ToString("D", CultureInfo.InvariantCulture)),
            ("ageDays", currentAge.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("redFlag", proposal.ExertionalRedFlagStopTriggered ? "1" : "0"),
            ("dayCount", proposal.WorkoutDays.Count.ToString(CultureInfo.InvariantCulture)));

        RoutineSafetyValidationResult validation = RoutineSafetyValidatorCore.Validate(proposal, currentAge, medicalProfile, activeGoalType);
        return CalculationOutcome.Success(validation, provenanceId, YouthResistanceCitation);
    }

    private static List<ExerciseProgressionSummaryDto> BuildAllExerciseProgressions(
        List<WorkoutSessionCalculationInput> windowSessions,
        ExactClinicalAge currentAge,
        List<string> provenanceIds)
    {
        var keys = windowSessions
            .SelectMany(static s => s.Sets)
            .Select(static set => (Code: set.ExerciseCode, set.IsUnilateral))
            .Distinct()
            .ToList();

        var summaries = new List<ExerciseProgressionSummaryDto>(keys.Count);
        foreach ((string code, bool unilateral) in keys)
        {
            CalculationOutcome<ExerciseProgressionEvaluation> eval = EvaluateExerciseProgression(windowSessions, code, unilateral, currentAge);
            if (eval.IsSuccess && eval.Value is not null)
            {
                summaries.Add(eval.Value.ToSummaryDto());
                provenanceIds.Add(eval.Value.CalculationProvenanceId);
            }
        }

        return summaries;
    }

    private static PediatricTrainingEnvelope BuildYouthEnvelope(
        int years,
        TrainingGoalType? activeGoalType,
        string provenanceId)
    {
        var guards = new List<string> { "PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN" };
        if (activeGoalType is TrainingGoalType.FatLoss or TrainingGoalType.BodyRecomposition)
        {
            guards.Add("PEDIATRIC_GROWTH_SAFE_BODY_COMPOSITION_GUARD");
        }

        if (years < 7)
        {
            guards.Add("PEDIATRIC_UNDER_7Y_PLAY_AND_MOTOR_SKILLS_ONLY");
            return new PediatricTrainingEnvelope(true, false, false, 10, 15, 7.0m, 3, 0m, guards, provenanceId);
        }

        if (years <= 11)
        {
            return new PediatricTrainingEnvelope(true, true, false, 10, 15, 7.0m, 3, 5.0m, guards, provenanceId);
        }

        if (years <= 14)
        {
            guards.Add("PEDIATRIC_PEAK_HEIGHT_VELOCITY_APOPHYSEAL_WATCH");
            return new PediatricTrainingEnvelope(true, true, false, 8, 15, 8.0m, 2, 5.0m, guards, provenanceId);
        }

        return new PediatricTrainingEnvelope(true, true, false, 8, 15, 8.0m, 2, 7.5m, guards, provenanceId);
    }

    private static string ClassifyAdherence(decimal rawPct)
    {
        if (rawPct < 50.0m)
        {
            return "LOW_ADHERENCE_CONSOLIDATE_FREQUENCY";
        }

        if (rawPct < 80.0m)
        {
            return "MODERATE_ADHERENCE";
        }

        return rawPct <= 110.0m ? "HIGH_CONSISTENT_ADHERENCE" : "UNPLANNED_EXTRA_FREQUENCY";
    }

    private static bool ValidateSetInput(
        WorkoutSetCalculationInput set,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;

        if (set.SetOrder < 1 || string.IsNullOrWhiteSpace(set.ExerciseCode) || !Enum.IsDefined(set.MovementPattern))
        {
            errorCode = "INVALID_WORKOUT_SET_METADATA";
            errorMessage = "Workout set requires SetOrder >= 1, non-empty ExerciseCode, and a canonical MovementPattern.";
            return false;
        }

        if (set.Reps is < 0 or > 1000)
        {
            errorCode = "INVALID_WORKOUT_REPS";
            errorMessage = "Workout set repetitions must be within [0, 1000].";
            return false;
        }

        if (set.LoadKg is < 0m or > 1000m)
        {
            errorCode = "INVALID_WORKOUT_LOAD_KG";
            errorMessage = "External load must be within [0.0, 1000.0] kg.";
            return false;
        }

        if (set.Rpe is < 1.0m or > 10.0m || set.Rir is < 0 or > 10)
        {
            errorCode = "INVALID_WORKOUT_EFFORT_METRIC";
            errorMessage = "RPE must be within [1.0, 10.0] and RIR within [0, 10].";
            return false;
        }

        if (set.PainSeverity is < 1 or > 10)
        {
            errorCode = "INVALID_PAIN_SEVERITY";
            errorMessage = "Pain severity must be within [1, 10] when specified.";
            return false;
        }

        if (set.Reps == 0 && set.DurationSeconds is null or <= 0 && set.DistanceMeters is null or <= 0m)
        {
            errorCode = "DEGENERATE_EMPTY_WORKOUT_SET";
            errorMessage = "Every workout set must record positive repetitions, duration, or distance.";
            return false;
        }

        return true;
    }
}
