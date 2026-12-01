using AiMedical.ClinicalEngine.Internal;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

internal static class TrainingProgressionEvaluatorCore
{
    public static RollingWorkloadMetrics ComputeRollingWorkloadCore(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        DateTimeOffset asOfUtc,
        string provenanceId)
    {
        var validSessions = sessions
            .Where(s => s.PerformedAtUtc <= asOfUtc)
            .OrderBy(s => s.PerformedAtUtc)
            .ToList();

        decimal[] weeklyTonnage = new decimal[4];
        decimal[] weeklyHardSets = new decimal[4];
        int sessionsIn28d = 0;

        foreach (WorkoutSessionCalculationInput session in validSessions)
        {
            decimal ageDays = (decimal)(asOfUtc - session.PerformedAtUtc).Ticks / TimeSpan.TicksPerDay;
            if (ageDays < 0m || ageDays >= 28m)
            {
                continue;
            }

            int bucket = Math.Clamp((int)(ageDays / 7m), 0, 3);
            sessionsIn28d++;
            weeklyTonnage[bucket] += SumSessionTonnage(session.Sets);
            weeklyHardSets[bucket] += CountHardWorkingSets(session.Sets);
        }

        decimal w0 = DecimalMath.Round(weeklyTonnage[0], 2);
        decimal w1 = DecimalMath.Round(weeklyTonnage[1], 2);
        decimal w2 = DecimalMath.Round(weeklyTonnage[2], 2);
        decimal w3 = DecimalMath.Round(weeklyTonnage[3], 2);
        decimal chronicAvg = DecimalMath.Round((w0 + w1 + w2 + w3) * 0.25m, 2);

        decimal? wowDeltaPct = w1 > 0m ? DecimalMath.Round(((w0 - w1) / w1) * 100m, 2) : null;
        bool tonnageSpike = wowDeltaPct is > 15.0m;
        bool hardSetSpike = weeklyHardSets[1] > 0m && (((weeklyHardSets[0] - weeklyHardSets[1]) / weeklyHardSets[1]) * 100m) > 15.0m;
        bool spikeDetected = tonnageSpike || hardSetSpike;

        decimal priorTwoWeekAvg = (w2 + w3) * 0.5m;
        bool postDeloadRebound = spikeDetected && priorTwoWeekAvg > 0m && w1 < (0.70m * priorTwoWeekAvg) && w0 <= (1.10m * priorTwoWeekAvg);

        var guards = new List<string>();
        if (spikeDetected)
        {
            guards.Add("WEEKLY_VOLUME_SPIKE_OVER_15_PCT");
        }

        decimal[] currency = (w0 + w1 + w2 + w3) > 0m ? [w0, w1, w2, w3] : weeklyHardSets;
        bool hasHistorySpan = validSessions.Count > 0 && (asOfUtc - validSessions[0].PerformedAtUtc) >= TimeSpan.FromDays(14);
        bool coldStart = !hasHistorySpan || sessionsIn28d < 4 || (currency[1] + currency[2] + currency[3]) <= 0m;

        if (coldStart)
        {
            guards.Add("INSUFFICIENT_CHRONIC_WORKLOAD_HISTORY_UNDER_14D");
            return new RollingWorkloadMetrics(w0, chronicAvg, null, null, wowDeltaPct, AcwrRiskZone.InsufficientChronicHistory, spikeDetected, postDeloadRebound, guards, provenanceId);
        }

        decimal coupled = DecimalMath.Round(currency[0] / ((currency[0] + currency[1] + currency[2] + currency[3]) * 0.25m), 2);
        decimal uncoupled = DecimalMath.Round(currency[0] / ((currency[1] + currency[2] + currency[3]) / 3m), 2);
        AcwrRiskZone zone = ClassifyAcwrZone(coupled, guards);

        return new RollingWorkloadMetrics(w0, chronicAvg, coupled, uncoupled, wowDeltaPct, zone, spikeDetected, postDeloadRebound, guards, provenanceId);
    }

    public static ExerciseProgressionEvaluation EvaluateExerciseCore(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        string exerciseCode,
        bool isUnilateral,
        ExactClinicalAge currentAge,
        string provenanceId)
    {
        List<ExposureSummary> exposures = ExtractExposures(sessions, exerciseCode, isUnilateral, currentAge);
        var guards = new List<string>();
        if (currentAge.IsPediatric)
        {
            guards.Add("PEDIATRIC_MAX_EFFORT_1RM_FORBIDDEN");
        }

        if (exposures.Count == 0)
        {
            return new ExerciseProgressionEvaluation(
                exerciseCode, exerciseCode, MovementPattern.Isolation, isUnilateral,
                ExerciseProgressionState.InsufficientExposures, false, null, null, null, null, null, 0m, null, 0, 0, false, guards, provenanceId);
        }

        ExposureSummary latest = exposures[^1];
        ExposureSummary? previous = exposures.Count >= 2 ? exposures[^2] : null;
        decimal? prevBestE1Rm = exposures.Count >= 2
            ? exposures.Take(exposures.Count - 1).Select(static e => e.BestE1RmKg).Where(static v => v.HasValue).Max()
            : null;
        decimal? e1RmDelta = latest.BestE1RmKg.HasValue && previous?.BestE1RmKg is not null
            ? DecimalMath.Round(latest.BestE1RmKg.Value - previous.BestE1RmKg.Value, 2)
            : null;

        bool recentPain = latest.HasPain || (previous?.HasPain ?? false);
        (ExerciseProgressionState state, bool readyToProgress, int stallDays) = DetermineProgressionState(exposures, recentPain, guards);

        return new ExerciseProgressionEvaluation(
            ExerciseCode: exerciseCode,
            ExerciseDisplayName: latest.DisplayName,
            MovementPattern: latest.Pattern,
            IsUnilateral: isUnilateral,
            State: state,
            IsReadyToProgressLoad: readyToProgress,
            LatestTopSetLoadKg: latest.TopSetLoadKg,
            LatestTopSetReps: latest.TopSetReps,
            LatestBestE1RmKg: latest.BestE1RmKg,
            PreviousBestE1RmKg: prevBestE1Rm,
            EstimatedOneRepMaxDeltaKg: e1RmDelta,
            LatestExposureTonnageKg: latest.TonnageKg,
            MeanWorkingRpe: latest.MeanRpe,
            ExposureCount: exposures.Count,
            StallSpanDays: stallDays,
            HasActivePainFlag: recentPain,
            GuardCodes: guards,
            CalculationProvenanceId: provenanceId);
    }

    public static IReadOnlyList<PainRegressionAlertDto> EvaluatePainAlertsCore(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        DateTimeOffset? asOfUtc)
    {
        var windowSessions = sessions
            .Where(s => !asOfUtc.HasValue || (s.PerformedAtUtc <= asOfUtc.Value && (asOfUtc.Value - s.PerformedAtUtc) <= TimeSpan.FromDays(28)))
            .OrderBy(s => s.PerformedAtUtc)
            .ToList();

        var alerts = new List<PainRegressionAlertDto>();
        EvaluateLatestExercisePainBlocks(windowSessions, alerts);
        EvaluateRecurrentMovementPatternPain(windowSessions, alerts);
        return alerts;
    }

    public static decimal SumSessionTonnage(IReadOnlyList<WorkoutSetCalculationInput> sets)
    {
        decimal sum = 0m;
        foreach (WorkoutSetCalculationInput set in sets)
        {
            if (set.LoadKg is > 0m && set.Reps > 0)
            {
                sum += set.Reps * set.LoadKg.Value;
            }
        }

        return DecimalMath.Round(sum, 2);
    }

    private static decimal CountHardWorkingSets(IReadOnlyList<WorkoutSetCalculationInput> sets) =>
        sets.Count(static s => !s.Rpe.HasValue || s.Rpe.Value >= 6.0m);

    private static AcwrRiskZone ClassifyAcwrZone(decimal coupledAcwr, List<string> guards)
    {
        if (coupledAcwr < 0.80m)
        {
            return AcwrRiskZone.UndertrainingOrDeload;
        }

        if (coupledAcwr <= 1.30m)
        {
            return AcwrRiskZone.OptimalSweetSpot;
        }

        if (coupledAcwr <= 1.50m)
        {
            guards.Add("WORKLOAD_ACWR_CAUTION_OVER_1_30");
            return AcwrRiskZone.ElevatedCautionZone;
        }

        guards.Add("WORKLOAD_ACWR_DANGER_OVER_1_50");
        return AcwrRiskZone.HighInjuryRiskSpike;
    }

    private static List<ExposureSummary> ExtractExposures(
        IReadOnlyList<WorkoutSessionCalculationInput> sessions,
        string exerciseCode,
        bool isUnilateral,
        ExactClinicalAge currentAge)
    {
        var result = new List<ExposureSummary>();
        foreach (WorkoutSessionCalculationInput session in sessions.OrderBy(static s => s.PerformedAtUtc))
        {
            var matchingSets = session.Sets
                .Where(s => string.Equals(s.ExerciseCode, exerciseCode, StringComparison.OrdinalIgnoreCase) && s.IsUnilateral == isUnilateral)
                .ToList();

            if (matchingSets.Count == 0)
            {
                continue;
            }

            result.Add(SummarizeSingleExposure(session, matchingSets, currentAge));
        }

        return result;
    }

    private static ExposureSummary SummarizeSingleExposure(
        WorkoutSessionCalculationInput session,
        List<WorkoutSetCalculationInput> sets,
        ExactClinicalAge currentAge)
    {
        decimal tonnage = SumSessionTonnage(sets);
        decimal? bestE1Rm = null;
        decimal bestPrimaryMetric = 0m;
        decimal? topLoad = null;
        int? topReps = null;
        decimal rpeSum = 0m;
        int rpeCount = 0;
        bool hasPain = false;

        foreach (WorkoutSetCalculationInput set in sets)
        {
            hasPain |= set.PainFlag;
            decimal? effectiveRpe = set.Rpe ?? (set.Rir.HasValue ? 10m - set.Rir.Value : null);
            if (effectiveRpe.HasValue)
            {
                rpeSum += effectiveRpe.Value;
                rpeCount++;
            }

            (decimal? setE1Rm, decimal setPrimary) = ComputeSetPrimaryMetric(set, currentAge);
            if (setE1Rm.HasValue && (!bestE1Rm.HasValue || setE1Rm.Value > bestE1Rm.Value))
            {
                bestE1Rm = setE1Rm.Value;
            }

            if (setPrimary >= bestPrimaryMetric)
            {
                bestPrimaryMetric = setPrimary;
                topLoad = set.LoadKg;
                topReps = set.Reps;
            }
        }

        decimal? meanRpe = rpeCount > 0 ? DecimalMath.Round(rpeSum / rpeCount, 2) : null;
        bool highFatigue = (meanRpe is >= 8.5m) || (session.SessionRpe is >= 9) || (session.PerceivedReadiness is <= 4);
        return new ExposureSummary(session.PerformedAtUtc, sets[0].ExerciseDisplayName, sets[0].MovementPattern, tonnage, bestE1Rm, bestPrimaryMetric, topLoad, topReps, meanRpe, hasPain, highFatigue);
    }

    private static (decimal? E1Rm, decimal PrimaryMetric) ComputeSetPrimaryMetric(WorkoutSetCalculationInput set, ExactClinicalAge currentAge)
    {
        if (set.LoadKg is > 0m && set.Reps > 0)
        {
            decimal load = set.LoadKg.Value;
            if (!currentAge.IsPediatric && set.Reps <= 12)
            {
                decimal e1Rm = set.Reps == 1
                    ? DecimalMath.Round(load, 2)
                    : DecimalMath.Round(((load * (1m + (set.Reps / 30m))) + ((load * 36m) / (37m - set.Reps))) * 0.5m, 2);
                return (e1Rm, e1Rm);
            }

            return (null, DecimalMath.Round(set.Reps * load, 2));
        }

        if (set.Reps > 0)
        {
            return (null, set.Reps);
        }

        return (null, set.DistanceMeters ?? set.DurationSeconds ?? 0m);
    }

    private static (ExerciseProgressionState State, bool ReadyToProgress, int StallDays) DetermineProgressionState(
        List<ExposureSummary> exposures,
        bool recentPain,
        List<string> guards)
    {
        if (recentPain)
        {
            guards.Add("PAIN_FLAG_ACTIVE_EXERCISE_BLOCK");
            return (ExerciseProgressionState.PainLimitedRegression, false, 0);
        }

        if (exposures.Count < 2)
        {
            return (ExerciseProgressionState.InsufficientExposures, false, 0);
        }

        ExposureSummary latest = exposures[^1];
        ExposureSummary prev = exposures[^2];
        decimal maxPrior = exposures.Take(exposures.Count - 1).Max(static e => e.PrimaryMetric);

        bool metricGain = maxPrior > 0m && latest.PrimaryMetric > (1.005m * maxPrior);
        bool rpeEfficiencyGain = latest.PrimaryMetric >= prev.PrimaryMetric && latest.MeanRpe.HasValue && prev.MeanRpe.HasValue && latest.MeanRpe.Value <= (prev.MeanRpe.Value - 1.0m);
        bool volumeGain = prev.TonnageKg > 0m && latest.TonnageKg >= (1.05m * prev.TonnageKg) && latest.PrimaryMetric >= (0.995m * prev.PrimaryMetric)
            && (!latest.MeanRpe.HasValue || !prev.MeanRpe.HasValue || latest.MeanRpe.Value <= (prev.MeanRpe.Value + 0.5m));

        if (metricGain || rpeEfficiencyGain || volumeGain)
        {
            bool ready = !latest.MeanRpe.HasValue || latest.MeanRpe.Value <= 8.5m;
            if (ready)
            {
                guards.Add("READY_TO_PROGRESS_LOAD");
            }

            return (ExerciseProgressionState.ProgressiveOverloadAchieved, ready, 0);
        }

        if (IsDeloadTriggered(exposures))
        {
            guards.Add("DELOAD_FATIGUE_BACKOFF_RECOMMENDED");
            return (ExerciseProgressionState.DeloadRecommended, false, 0);
        }

        if (exposures.Count >= 3 && IsPlateauTriggered(exposures, out int stallDays))
        {
            guards.Add("PLATEAU_DETECTED_ACROSS_EXPOSURES");
            return (ExerciseProgressionState.PlateauDetected, false, stallDays);
        }

        bool submaxReady = latest.MeanRpe is <= 7.5m;
        if (submaxReady)
        {
            guards.Add("READY_TO_PROGRESS_LOAD");
        }

        return (ExerciseProgressionState.Maintaining, submaxReady, 0);
    }

    private static bool IsDeloadTriggered(List<ExposureSummary> exposures)
    {
        ExposureSummary latest = exposures[^1];
        ExposureSummary prev = exposures[^2];

        bool sharpDropUnderFatigue = prev.PrimaryMetric > 0m && latest.PrimaryMetric < (0.95m * prev.PrimaryMetric) && latest.HighFatigue;
        bool twoConsecutiveDeclines = exposures.Count >= 3
            && latest.PrimaryMetric < prev.PrimaryMetric
            && prev.PrimaryMetric < exposures[^3].PrimaryMetric
            && (latest.HighFatigue || prev.HighFatigue);
        bool extremeRpeRepDrop = latest.MeanRpe is >= 9.5m && prev.MeanRpe is >= 9.5m && latest.TonnageKg < prev.TonnageKg;

        return sharpDropUnderFatigue || twoConsecutiveDeclines || extremeRpeRepDrop;
    }

    private static bool IsPlateauTriggered(List<ExposureSummary> exposures, out int stallDays)
    {
        int tailCount = Math.Min(3, exposures.Count);
        List<ExposureSummary> window = exposures.Skip(exposures.Count - tailCount).ToList();
        decimal baselinePeak = window[0].PrimaryMetric;
        ExposureSummary latest = window[^1];

        bool flatPerformance = baselinePeak > 0m && latest.PrimaryMetric <= (1.005m * baselinePeak);
        bool nearCapacityOrFlatVolume = (latest.MeanRpe is >= 8.0m) || (latest.TonnageKg <= window[0].TonnageKg);
        if (flatPerformance && nearCapacityOrFlatVolume)
        {
            decimal spanDays = (decimal)(latest.PerformedAtUtc - window[0].PerformedAtUtc).Ticks / TimeSpan.TicksPerDay;
            stallDays = Math.Max(0, (int)DecimalMath.Round(spanDays, 0));
            return true;
        }

        stallDays = 0;
        return false;
    }

    private static void EvaluateLatestExercisePainBlocks(
        List<WorkoutSessionCalculationInput> windowSessions,
        List<PainRegressionAlertDto> alerts)
    {
        var groupedByExercise = windowSessions
            .SelectMany(s => s.Sets.Select(set => (Session: s, Set: set)))
            .GroupBy(x => x.Set.ExerciseCode, StringComparer.OrdinalIgnoreCase);

        foreach (IGrouping<string, (WorkoutSessionCalculationInput Session, WorkoutSetCalculationInput Set)> group in groupedByExercise)
        {
            DateTimeOffset latestSessionTime = group.Max(static x => x.Session.PerformedAtUtc);
            var latestSets = group.Where(x => x.Session.PerformedAtUtc == latestSessionTime && x.Set.PainFlag).Select(static x => x.Set).ToList();
            if (latestSets.Count == 0)
            {
                continue;
            }

            decimal? lastPainFreeLoad = group
                .Where(static x => !x.Set.PainFlag && x.Set.LoadKg is > 0m)
                .OrderByDescending(static x => x.Session.PerformedAtUtc)
                .Select(static x => x.Set.LoadKg)
                .FirstOrDefault();

            WorkoutSetCalculationInput worst = latestSets.OrderByDescending(static s => s.PainSeverity ?? 0).First();
            alerts.Add(new PainRegressionAlertDto(
                ExerciseCode: worst.ExerciseCode,
                MovementPattern: worst.MovementPattern,
                PainLocation: worst.PainLocation,
                MaxPainSeverity: latestSets.Max(static s => s.PainSeverity),
                LastPainFreeLoadKg: lastPainFreeLoad,
                PainTriggerLoadKg: latestSets.Select(static s => s.LoadKg).FirstOrDefault(static l => l.HasValue),
                AlertCode: "PAIN_FLAG_ACTIVE_EXERCISE_BLOCK"));
        }
    }

    private static void EvaluateRecurrentMovementPatternPain(
        List<WorkoutSessionCalculationInput> windowSessions,
        List<PainRegressionAlertDto> alerts)
    {
        var patternGroups = windowSessions
            .SelectMany(s => s.Sets.Where(static set => set.PainFlag).Select(set => (s.WorkoutSessionId, Set: set)))
            .GroupBy(static x => x.Set.MovementPattern);

        foreach (IGrouping<MovementPattern, (string WorkoutSessionId, WorkoutSetCalculationInput Set)> group in patternGroups)
        {
            int distinctPainSessions = group.Select(static x => x.WorkoutSessionId).Distinct(StringComparer.Ordinal).Count();
            int? maxSeverity = group.Max(static x => x.Set.PainSeverity);
            if (distinctPainSessions < 2 && (maxSeverity ?? 0) < 7)
            {
                continue;
            }

            WorkoutSetCalculationInput representative = group.OrderByDescending(static x => x.Set.PainSeverity ?? 0).First().Set;
            alerts.Add(new PainRegressionAlertDto(
                ExerciseCode: representative.ExerciseCode,
                MovementPattern: group.Key,
                PainLocation: representative.PainLocation,
                MaxPainSeverity: maxSeverity,
                LastPainFreeLoadKg: null,
                PainTriggerLoadKg: representative.LoadKg,
                AlertCode: "RECURRENT_MOVEMENT_PATTERN_PAIN_ALERT"));
        }
    }

    private sealed record ExposureSummary(
        DateTimeOffset PerformedAtUtc,
        string DisplayName,
        MovementPattern Pattern,
        decimal TonnageKg,
        decimal? BestE1RmKg,
        decimal PrimaryMetric,
        decimal? TopSetLoadKg,
        int? TopSetReps,
        decimal? MeanRpe,
        bool HasPain,
        bool HighFatigue);
}
