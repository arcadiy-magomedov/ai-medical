using System.Globalization;
using System.Text;
using System.Text.Json;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Observability;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using static AiMedical.Cli.CliWireContracts;

namespace AiMedical.Cli;

/// <summary>
/// Implements <c>aimed telemetry summary [--hours 24] [--json]</c> over strictly PHI-free <c>control.db.telemetry_events</c>.
/// </summary>
internal static class CliTelemetryCommands
{
    public static async Task<int> ExecuteTelemetrySummaryAsync(
        int hours,
        CliInvocationContext context,
        CancellationToken ct)
    {
        if (hours is < 1 or > 8760)
        {
            throw new CliCommandException(CliExitCode.InvalidUsage, "Option '--hours' must be between 1 and 8760.");
        }

        CliConfigurationResolver.EnsureTelemetryDisabledForCommand(context.Environment);
        string dataRoot = CliConfigurationResolver.ResolveAndValidateDataRoot(
            context.CliDataRoot,
            context.CliDataRootExplicit,
            context.Environment);

        DateTimeOffset nowUtc = context.TimeProvider.GetUtcNow();
        DateTimeOffset sinceUtc = nowUtc.AddHours(-hours);

        using VaultKeyManager keyManager = CliConfigurationResolver.CreateVaultKeyManager(dataRoot, context.Environment);
        SqlCipherConnectionFactory factory = new(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, context.TimeProvider, ct).ConfigureAwait(false);
        SqliteControlPlaneRepository controlRepo = new(factory);

        IReadOnlyList<TelemetryEventRecord> events = await controlRepo
            .ListTelemetryEventsSinceAsync(sinceUtc, ct)
            .ConfigureAwait(false);

        TelemetrySummaryJsonResponseDto summary = BuildSummaryReport(events, hours, sinceUtc, nowUtc);
        if (context.JsonOutput)
        {
            string json = JsonSerializer.Serialize(summary, CliJsonContext.Default.TelemetrySummaryJsonResponseDto);
            await context.Stdout.WriteLineAsync(json).ConfigureAwait(false);
        }
        else
        {
            await context.Stdout.WriteLineAsync(FormatHumanSummary(summary)).ConfigureAwait(false);
        }

        return (int)CliExitCode.Success;
    }

    internal static TelemetrySummaryJsonResponseDto BuildSummaryReport(
        IReadOnlyList<TelemetryEventRecord> events,
        int hours,
        DateTimeOffset sinceUtc,
        DateTimeOffset nowUtc)
    {
        int updatesTotal = events.Count(static e => string.Equals(e.MetricName, AiMedicalTelemetry.TelegramUpdatesMetric, StringComparison.Ordinal));
        LatencyPercentilesDto gateWait = ComputeMetricLatencies(events, AiMedicalTelemetry.TelegramTurnGateWaitMsMetric);
        LatencyPercentilesDto turnLat = ComputeMetricLatencies(events, AiMedicalTelemetry.TelegramTurnDurationMsMetric);
        LatencyPercentilesDto ingestLat = ComputeMetricLatencies(events, AiMedicalTelemetry.IngestionDurationMsMetric);
        LatencyPercentilesDto llmLat = ComputeMetricLatencies(events, AiMedicalTelemetry.LlmStageDurationMsMetric);

        IReadOnlyList<LlmStageTelemetryItemDto> llmStages = BuildLlmStageSummaries(events);
        IReadOnlyList<IngestionRouteTelemetryItemDto> ingestionRoutes = BuildIngestionRouteSummaries(events);
        IReadOnlyList<IdentityGuardBranchItemDto> identityBranches = BuildIdentityBranchSummaries(events);
        HitlExtractionsSummaryDto hitl = BuildHitlSummary(events);
        GateQualitySummaryDto clinicalGate = BuildGateSummary(events, AiMedicalTelemetry.ClinicalGateVerdictsMetric, includeGrounding: true);
        GateQualitySummaryDto trainerGate = BuildGateSummary(events, AiMedicalTelemetry.TrainerGateVerdictsMetric, includeGrounding: false);
        IReadOnlyList<DefectCodeSummaryItemDto> topDefects = BuildTopDefects(events);
        IReadOnlyList<ToolReliabilityItemDto> tools = BuildToolSummaries(events);

        return new TelemetrySummaryJsonResponseDto(
            Ok: true,
            WindowHours: hours,
            SinceUtc: FormatIsoUtc(sinceUtc),
            GeneratedAtUtc: FormatIsoUtc(nowUtc),
            TotalEvents: events.Count,
            TelegramUpdatesTotal: updatesTotal,
            TurnGateWaitMs: gateWait,
            TurnLatencyMs: turnLat,
            IngestionLatencyMs: ingestLat,
            LlmStageLatencyMs: llmLat,
            LlmStages: llmStages,
            IngestionRoutes: ingestionRoutes,
            IdentityGuardBranches: identityBranches,
            HitlExtractions: hitl,
            ClinicalGate: clinicalGate,
            TrainerGate: trainerGate,
            TopDefectCodes: topDefects,
            Tools: tools);
    }

    private static List<LlmStageTelemetryItemDto> BuildLlmStageSummaries(IReadOnlyList<TelemetryEventRecord> events)
    {
        var durationEvents = events
            .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.LlmStageDurationMsMetric, StringComparison.Ordinal))
            .GroupBy(static e => GetTagOrDefault(e.Tags, "role", "unknown"), StringComparer.Ordinal)
            .OrderBy(static g => g.Key, StringComparer.Ordinal);

        List<LlmStageTelemetryItemDto> result = [];
        foreach (IGrouping<string, TelemetryEventRecord> group in durationEvents)
        {
            List<TelemetryEventRecord> rows = [.. group];
            int succeeded = rows.Count(static r => string.Equals(r.Outcome, "succeeded", StringComparison.Ordinal));
            int failed = rows.Count - succeeded;
            int fallbacks = rows.Count(static r => string.Equals(GetTagOrDefault(r.Tags, "schema_fallback", "false"), "true", StringComparison.OrdinalIgnoreCase));
            LatencyPercentilesDto pct = ComputePercentiles(rows.Select(static r => r.DurationMs).OfType<double>());
            result.Add(new LlmStageTelemetryItemDto(group.Key, rows.Count, succeeded, failed, fallbacks, pct.P50Ms, pct.P95Ms));
        }

        return result;
    }

    private static List<IngestionRouteTelemetryItemDto> BuildIngestionRouteSummaries(IReadOnlyList<TelemetryEventRecord> events) =>
        events
            .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.IngestionDurationMsMetric, StringComparison.Ordinal))
            .GroupBy(static e => (Route: GetTagOrDefault(e.Tags, "route", "unknown"), Mime: GetTagOrDefault(e.Tags, "mime_type", "unknown")))
            .Select(static g =>
            {
                LatencyPercentilesDto pct = ComputePercentiles(g.Select(static r => r.DurationMs).OfType<double>());
                return new IngestionRouteTelemetryItemDto(g.Key.Route, g.Key.Mime, pct.Count, pct.P50Ms, pct.P95Ms);
            })
            .OrderByDescending(static x => x.Count)
            .ThenBy(static x => x.Route, StringComparer.Ordinal)
            .ToList();

    private static List<IdentityGuardBranchItemDto> BuildIdentityBranchSummaries(IReadOnlyList<TelemetryEventRecord> events) =>
        events
            .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.IdentityGuardMetric, StringComparison.Ordinal))
            .GroupBy(static e => GetTagOrDefault(e.Tags, "branch", e.Outcome), StringComparer.Ordinal)
            .Select(static g => new IdentityGuardBranchItemDto(g.Key, g.Count()))
            .OrderByDescending(static x => x.Count)
            .ThenBy(static x => x.Branch, StringComparer.Ordinal)
            .ToList();

    private static HitlExtractionsSummaryDto BuildHitlSummary(IReadOnlyList<TelemetryEventRecord> events)
    {
        List<TelemetryEventRecord> hitlRows = events
            .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.HitlExtractionsMetric, StringComparison.Ordinal))
            .ToList();
        int staged = hitlRows.Count(static r => string.Equals(GetTagOrDefault(r.Tags, "status", r.Outcome), "staged", StringComparison.Ordinal));
        int confirmed = hitlRows.Count(static r => string.Equals(GetTagOrDefault(r.Tags, "status", r.Outcome), "confirmed", StringComparison.Ordinal));
        int discarded = hitlRows.Count(static r => string.Equals(GetTagOrDefault(r.Tags, "status", r.Outcome), "discarded", StringComparison.Ordinal));
        return new HitlExtractionsSummaryDto(staged, confirmed, discarded);
    }

    private static GateQualitySummaryDto BuildGateSummary(
        IReadOnlyList<TelemetryEventRecord> events,
        string verdictMetricName,
        bool includeGrounding)
    {
        List<string> outcomes = events
            .Where(e => string.Equals(e.MetricName, verdictMetricName, StringComparison.Ordinal))
            .Select(static e => GetTagOrDefault(e.Tags, "final_outcome", e.Outcome))
            .ToList();

        int firstPass = outcomes.Count(static o => string.Equals(o, AiMedicalTelemetry.OutcomeApprovedFirstPass, StringComparison.Ordinal));
        int afterRevision = outcomes.Count(static o => string.Equals(o, AiMedicalTelemetry.OutcomeApprovedAfterRevision, StringComparison.Ordinal));
        int fallback = outcomes.Count(static o => string.Equals(o, AiMedicalTelemetry.OutcomeDeterministicFallback, StringComparison.Ordinal));
        int emergency = outcomes.Count(static o => string.Equals(o, AiMedicalTelemetry.OutcomeEmergencyShortCircuit, StringComparison.Ordinal));

        int evaluated = firstPass + afterRevision + fallback;
        int challenged = afterRevision + fallback;
        double firstPassRate = evaluated > 0 ? Round4((double)firstPass / evaluated) : 0.0;
        double recoveryRate = challenged > 0 ? Round4((double)afterRevision / challenged) : 0.0;
        double fallbackRate = evaluated > 0 ? Round4((double)fallback / evaluated) : 0.0;

        double meanGrounding = 0.0;
        if (includeGrounding)
        {
            List<double> ratios = events
                .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.ClaimGroundingRatioMetric, StringComparison.Ordinal) && e.NumericValue.HasValue)
                .Select(static e => e.NumericValue!.Value)
                .ToList();
            if (ratios.Count > 0)
            {
                meanGrounding = Round4(ratios.Average());
            }
        }

        return new GateQualitySummaryDto(
            TotalEvaluatedTurns: evaluated,
            EmergencyShortCircuitCount: emergency,
            ApprovedFirstPassCount: firstPass,
            ApprovedAfterRevisionCount: afterRevision,
            DeterministicFallbackCount: fallback,
            FirstPassApprovalRate: firstPassRate,
            RevisionRecoveryRate: recoveryRate,
            FallbackRate: fallbackRate,
            MeanClaimGroundingRatio: meanGrounding);
    }

    private static List<DefectCodeSummaryItemDto> BuildTopDefects(IReadOnlyList<TelemetryEventRecord> events)
    {
        IEnumerable<(string Gate, string Code)> clinical = events
            .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.ClinicalGateDefectsMetric, StringComparison.Ordinal))
            .Select(static e => ("clinical", GetTagOrDefault(e.Tags, "defect_code", e.Outcome)));
        IEnumerable<(string Gate, string Code)> trainer = events
            .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.TrainerGateDefectsMetric, StringComparison.Ordinal))
            .Select(static e => ("trainer", GetTagOrDefault(e.Tags, "defect_code", e.Outcome)));

        return clinical
            .Concat(trainer)
            .Where(static x => !string.IsNullOrWhiteSpace(x.Code))
            .GroupBy(static x => (x.Gate, x.Code))
            .Select(static g => new DefectCodeSummaryItemDto(g.Key.Code, g.Key.Gate, g.Count()))
            .OrderByDescending(static x => x.Count)
            .ThenBy(static x => x.DefectCode, StringComparer.Ordinal)
            .Take(20)
            .ToList();
    }

    private static List<ToolReliabilityItemDto> BuildToolSummaries(IReadOnlyList<TelemetryEventRecord> events) =>
        events
            .Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.ToolDurationMsMetric, StringComparison.Ordinal))
            .GroupBy(static e => GetTagOrDefault(e.Tags, "tool_name", "unknown"), StringComparer.Ordinal)
            .Select(static g =>
            {
                List<TelemetryEventRecord> rows = [.. g];
                int total = rows.Count;
                int successes = rows.Count(static r => string.Equals(GetTagOrDefault(r.Tags, "success", "true"), "true", StringComparison.OrdinalIgnoreCase));
                int empties = rows.Count(static r => string.Equals(GetTagOrDefault(r.Tags, "empty_result", "false"), "true", StringComparison.OrdinalIgnoreCase));
                LatencyPercentilesDto pct = ComputePercentiles(rows.Select(static r => r.DurationMs).OfType<double>());
                return new ToolReliabilityItemDto(
                    ToolName: g.Key,
                    Executions: total,
                    SuccessCount: successes,
                    FailureCount: total - successes,
                    EmptyResultCount: empties,
                    SuccessRate: total > 0 ? Round4((double)successes / total) : 0.0,
                    EmptyResultRate: total > 0 ? Round4((double)empties / total) : 0.0,
                    P50Ms: pct.P50Ms,
                    P95Ms: pct.P95Ms);
            })
            .OrderByDescending(static x => x.Executions)
            .ThenBy(static x => x.ToolName, StringComparer.Ordinal)
            .ToList();

    private static LatencyPercentilesDto ComputeMetricLatencies(
        IReadOnlyList<TelemetryEventRecord> events,
        string metricName) =>
        ComputePercentiles(events
            .Where(e => string.Equals(e.MetricName, metricName, StringComparison.Ordinal) && e.DurationMs.HasValue)
            .Select(static e => e.DurationMs!.Value));

    internal static LatencyPercentilesDto ComputePercentiles(IEnumerable<double> rawValues)
    {
        List<double> sorted = [.. rawValues.Where(static v => !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0.0)];
        if (sorted.Count == 0)
        {
            return new LatencyPercentilesDto(0, 0.0, 0.0);
        }

        sorted.Sort();
        double p50 = Round2(InterpolatePercentile(sorted, 0.50));
        double p95 = Round2(InterpolatePercentile(sorted, 0.95));
        return new LatencyPercentilesDto(sorted.Count, p50, p95);
    }

    private static double InterpolatePercentile(List<double> sorted, double quantile)
    {
        if (sorted.Count == 1)
        {
            return sorted[0];
        }

        double pos = quantile * (sorted.Count - 1);
        int lower = (int)Math.Floor(pos);
        int upper = (int)Math.Ceiling(pos);
        if (lower == upper)
        {
            return sorted[lower];
        }

        double weight = pos - lower;
        return sorted[lower] + ((sorted[upper] - sorted[lower]) * weight);
    }

    private static string FormatHumanSummary(TelemetrySummaryJsonResponseDto s)
    {
        StringBuilder sb = new(1024);
        sb.AppendLine(CultureInfo.InvariantCulture, $"AiMedical Telemetry Summary (last {s.WindowHours}h, events={s.TotalEvents})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Telegram updates: {s.TelegramUpdatesTotal} | Turn latency p50={s.TurnLatencyMs.P50Ms:0.##}ms p95={s.TurnLatencyMs.P95Ms:0.##}ms (n={s.TurnLatencyMs.Count}) | Gate wait p95={s.TurnGateWaitMs.P95Ms:0.##}ms");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Ingestion: n={s.IngestionLatencyMs.Count} p50={s.IngestionLatencyMs.P50Ms:0.##}ms p95={s.IngestionLatencyMs.P95Ms:0.##}ms | HITL staged={s.HitlExtractions.Staged} confirmed={s.HitlExtractions.Confirmed} discarded={s.HitlExtractions.Discarded}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Clinical gate: evaluated={s.ClinicalGate.TotalEvaluatedTurns} firstPassRate={s.ClinicalGate.FirstPassApprovalRate:P1} revisionRecoveryRate={s.ClinicalGate.RevisionRecoveryRate:P1} fallbackRate={s.ClinicalGate.FallbackRate:P1} groundingRatio={s.ClinicalGate.MeanClaimGroundingRatio:0.000}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Trainer gate:  evaluated={s.TrainerGate.TotalEvaluatedTurns} firstPassRate={s.TrainerGate.FirstPassApprovalRate:P1} revisionRecoveryRate={s.TrainerGate.RevisionRecoveryRate:P1} fallbackRate={s.TrainerGate.FallbackRate:P1}");
        AppendHumanCollectionLines(sb, s);
        return sb.ToString().TrimEnd();
    }

    private static void AppendHumanCollectionLines(StringBuilder sb, TelemetrySummaryJsonResponseDto s)
    {
        if (s.IngestionRoutes.Count > 0)
        {
            sb.AppendLine("Ingestion routes: " + string.Join(", ", s.IngestionRoutes.Select(static r =>
                string.Create(CultureInfo.InvariantCulture, $"{r.Route}[{r.MimeType}]={r.Count} (p95={r.P95Ms:0.##}ms)"))));
        }

        if (s.TopDefectCodes.Count > 0)
        {
            sb.AppendLine("Top defect codes: " + string.Join(", ", s.TopDefectCodes.Select(static d =>
                string.Create(CultureInfo.InvariantCulture, $"{d.Gate}:{d.DefectCode}={d.Count}"))));
        }

        if (s.Tools.Count > 0)
        {
            sb.AppendLine("Tool reliability: " + string.Join(", ", s.Tools.Select(static t =>
                string.Create(CultureInfo.InvariantCulture, $"{t.ToolName}(n={t.Executions}, ok={t.SuccessRate:P0}, empty={t.EmptyResultRate:P0}, p95={t.P95Ms:0.##}ms)"))));
        }
    }

    private static string GetTagOrDefault(IReadOnlyDictionary<string, string> tags, string key, string fallback) =>
        tags.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    private static string FormatIsoUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static double Round2(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static double Round4(double value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);
}
