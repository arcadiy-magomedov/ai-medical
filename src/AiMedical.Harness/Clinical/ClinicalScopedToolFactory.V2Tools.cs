using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AiMedical.ClinicalEngine.Longitudinal;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Longitudinal;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Harness.Sandbox;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Clinical;

public static partial class ClinicalScopedToolFactory
{
    private const int RawRowCapPerSeries = 50;

    private static List<AIFunction> CreateDataGatedFlatQueryTools(ClinicalScopedToolContext ctx)
    {
        ClinicalDataDomainAvailability? avail = ctx.AvailableDataDomains;
        List<AIFunction> tools = [];

        if (avail is null || avail.HasHealthIndicators)
        {
            tools.Add(CreateQueryHealthIndicatorsTool(ctx));
        }

        if (avail is null || avail.HasMedications)
        {
            tools.Add(CreateQueryMedicationsFlatTool(ctx));
        }

        if (avail is null || avail.HasTimelineEvents)
        {
            tools.Add(CreateQueryTemporalEventsTool(ctx));
        }

        if (avail is null || avail.HasClinicalDocuments)
        {
            tools.Add(CreateQueryClinicalDocumentsFlatTool(ctx));
        }

        return tools;
    }

    private static AIFunction CreateQueryHealthIndicatorsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (
                string[]? keywords = null,
                string[]? indicators = null,
                string? start = null,
                string? end = null,
                string? view = null,
                CancellationToken ct = default) =>
            {
                DateOnly? startDate = ParseOptionalLocalDate(start);
                DateOnly? endDate = ParseOptionalLocalDate(end);
                SwapIfInverted(ref startDate, ref endDate);

                IReadOnlyCollection<string>? seriesFilter = indicators is { Length: > 0 } ? indicators : null;
                IReadOnlyList<ActiveSeriesObservationRecord> allRows = await ctx.Scope
                    .QueryActiveSeriesObservationsAsync(seriesFilter, startDate, endDate, int.MaxValue, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordActiveSeriesObservations(allRows);

                string mode = string.IsNullOrWhiteSpace(view) ? "catalogue" : NameKeyFolder.ToLowerInvariantFast(view.Trim());
                bool noSelector = (keywords is null || keywords.Length == 0) && (indicators is null || indicators.Length == 0);
                if (noSelector || string.Equals(mode, "catalogue", StringComparison.Ordinal))
                {
                    return BuildCatalogueEnvelope(allRows, ctx);
                }

                List<ActiveSeriesObservationRecord> matched = FilterByKeywords(allRows, keywords);
                return BuildSelectedIndicatorsView(matched, mode, ctx);
            },
            name: "query_health_indicators",
            description: "Unified flat query tool for labs, vitals, symptoms, and conditions. Omit keywords/indicators to inspect the patient's series catalogue; pass indicators (series_id[]) and view ('latest'|'raw'|'stats'|'trend'|'longitudinal'|'day'|'week'|'month') for detailed analysis.");

    private static object BuildCatalogueEnvelope(IReadOnlyList<ActiveSeriesObservationRecord> rows, ClinicalScopedToolContext ctx)
    {
        var seriesItems = rows
            .GroupBy(static r => r.SeriesId, StringComparer.Ordinal)
            .OrderByDescending(static g => g.Max(static x => x.LocalDate))
            .Select(g =>
            {
                ActiveSeriesObservationRecord last = g.OrderBy(static x => x.LocalDate).Last();
                string label = !string.IsNullOrEmpty(last.DisplayNameEn)
                    ? last.DisplayNameEn
                    : ctx.PiiScrubber.Scrub(last.NameText, ctx.KnownPatientNames);
                return new
                {
                    SeriesId = g.Key,
                    Label = label,
                    UnitUcum = last.CanonicalUnitUcum,
                    PointCount = g.Count(),
                    FirstDate = g.Min(static x => x.LocalDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    LastDate = last.LocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                };
            })
            .ToList();

        return new
        {
            View = "catalogue",
            NextSteps = "use_indicators",
            SeriesCount = seriesItems.Count,
            Series = seriesItems,
        };
    }

    private static List<ActiveSeriesObservationRecord> FilterByKeywords(
        IReadOnlyList<ActiveSeriesObservationRecord> rows,
        string[]? keywords)
    {
        if (keywords is null || keywords.Length == 0)
        {
            return [.. rows];
        }

        string[] needles = [.. keywords.Where(static k => !string.IsNullOrWhiteSpace(k)).Select(NameKeyFolder.FoldKey)];
        if (needles.Length == 0)
        {
            return [.. rows];
        }

        return rows
            .Where(r => Array.Exists(needles, n =>
                r.NameKey.Contains(n, StringComparison.Ordinal)
                || NameKeyFolder.ToLowerInvariantFast(r.DisplayNameEn).Contains(n, StringComparison.Ordinal)
                || NameKeyFolder.ToLowerInvariantFast(r.SeriesId).Contains(n, StringComparison.Ordinal)))
            .ToList();
    }

    private static object BuildSelectedIndicatorsView(
        List<ActiveSeriesObservationRecord> matched,
        string mode,
        ClinicalScopedToolContext ctx)
    {
        int ageYears = ResolvePatientAgeYears(ctx);
        var seriesResults = new List<object>();
        bool anyCut = false;
        int cutTotal = 0;

        foreach (var group in matched.GroupBy(static r => r.SeriesId, StringComparer.Ordinal))
        {
            List<ActiveSeriesObservationRecord> ordered = [.. group.OrderBy(static x => x.LocalDate).ThenBy(static x => x.ObservedAtUtc)];
            if (string.Equals(mode, "longitudinal", StringComparison.Ordinal) || string.Equals(mode, "trend", StringComparison.Ordinal))
            {
                seriesResults.Add(BuildLongitudinalSeriesPayload(group.Key, ordered, ageYears, ctx));
            }
            else if (string.Equals(mode, "stats", StringComparison.Ordinal))
            {
                seriesResults.Add(BuildStatsSeriesPayload(group.Key, ordered, ctx));
            }
            else
            {
                bool isLatest = string.Equals(mode, "latest", StringComparison.Ordinal);
                int cap = isLatest ? 1 : RawRowCapPerSeries;
                if (!isLatest && ordered.Count > cap)
                {
                    anyCut = true;
                    cutTotal += ordered.Count - cap;
                }

                List<ActiveSeriesObservationRecord> slice = ordered.Skip(Math.Max(0, ordered.Count - cap)).ToList();
                seriesResults.Add(BuildRawRowsPayload(group.Key, slice, ordered.Count, ctx));
            }
        }

        string? cutBanner = anyCut
            ? string.Create(CultureInfo.InvariantCulture, $"CUT_NOTICE: {cutTotal} older row(s) omitted due to {RawRowCapPerSeries}-row per-series display cap; narrow start/end or use view='stats'/'longitudinal'.")
            : null;

        return new { CutBanner = cutBanner, View = mode, Series = seriesResults };
    }

    private static object BuildLongitudinalSeriesPayload(
        string seriesId,
        List<ActiveSeriesObservationRecord> ordered,
        int ageYears,
        ClinicalScopedToolContext ctx)
    {
        List<SeriesDataPoint> pts = ToSeriesDataPoints(ordered);
        SetpointEvaluationResult sp = SetpointCalculator.Evaluate(seriesId, pts, ageYears);
        RcvEvaluationResult rcv = RcvCalculator.EvaluateLatestShift(seriesId, pts, isTargetedSingleMarker: true);
        TheilSenTrendResult trend = TheilSenTrendCalculator.Evaluate(pts, sp.PosteriorSetpoint);

        string provId = MintProvenanceId($"longitudinal|{seriesId}|{ordered.Count}|{ordered[^1].ObservationId:D}");
        ctx.Ledger.RecordCalculation(provId, $"Longitudinal({seriesId}, Setpoint={sp.PosteriorSetpoint}, RCV={rcv.Classification}, Shape={trend.Shape})");

        return new
        {
            SeriesId = seriesId,
            CalculationProvenanceId = provId,
            LatestRid = $"obs:{ordered[^1].ObservationId:D}",
            Setpoint = sp,
            Rcv = rcv,
            Trend = trend,
        };
    }

    private static object BuildStatsSeriesPayload(
        string seriesId,
        List<ActiveSeriesObservationRecord> ordered,
        ClinicalScopedToolContext ctx)
    {
        List<decimal> nums = [.. ordered.Where(static o => o.CanonicalValue.HasValue && string.IsNullOrEmpty(o.Comparator)).Select(static o => o.CanonicalValue!.Value)];
        nums.Sort();
        decimal? median = nums.Count > 0 ? TheilSenTrendCalculator.PercentileSorted(nums, 0.50m) : null;
        string provId = MintProvenanceId($"stats|{seriesId}|{nums.Count}|{ordered[^1].ObservationId:D}");
        ctx.Ledger.RecordCalculation(provId, $"SeriesStats({seriesId}, n={nums.Count})");

        return new
        {
            SeriesId = seriesId,
            CalculationProvenanceId = provId,
            Count = ordered.Count,
            NumericCount = nums.Count,
            UnitUcum = ordered[^1].CanonicalUnitUcum,
            Min = nums.Count > 0 ? FormatInvariant(nums[0]) : null,
            Max = nums.Count > 0 ? FormatInvariant(nums[^1]) : null,
            Mean = nums.Count > 0 ? FormatInvariant(Math.Round(nums.Average(), 4)) : null,
            Median = median.HasValue ? FormatInvariant(Math.Round(median.Value, 4)) : null,
            FirstDate = ordered[0].LocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            LastDate = ordered[^1].LocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            LatestRid = $"obs:{ordered[^1].ObservationId:D}",
        };
    }

    private static object BuildRawRowsPayload(
        string seriesId,
        List<ActiveSeriesObservationRecord> slice,
        int totalCount,
        ClinicalScopedToolContext ctx) =>
        new
        {
            SeriesId = seriesId,
            TotalPoints = totalCount,
            ReturnedPoints = slice.Count,
            Rows = slice.Select(r => new
            {
                Rid = $"obs:{r.ObservationId:D}",
                Date = r.LocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Name = !string.IsNullOrEmpty(r.DisplayNameEn) ? r.DisplayNameEn : ctx.PiiScrubber.Scrub(r.NameText, ctx.KnownPatientNames),
                Comparator = r.Comparator,
                CanonicalValue = FormatInvariant(r.CanonicalValue),
                CanonicalUnit = r.CanonicalUnitUcum,
                PrintedValue = ctx.PiiScrubber.Scrub(r.ValueText, ctx.KnownPatientNames),
                PrintedUnit = r.UnitText,
                Flag = r.ComputedFlag,
                Polarity = r.AssertionPolarity,
                DocumentRid = r.SourceDocumentId.HasValue ? $"doc:{r.SourceDocumentId.Value:D}" : null,
            }).ToList(),
        };

    private static AIFunction CreateQueryMedicationsFlatTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string? view = null, string[]? keywords = null, string? start = null, string? end = null, CancellationToken ct = default) =>
            {
                DateOnly? startDate = ParseOptionalLocalDate(start);
                DateOnly? endDate = ParseOptionalLocalDate(end);
                SwapIfInverted(ref startDate, ref endDate);
                bool activeOnly = !string.Equals(view, "history", StringComparison.OrdinalIgnoreCase);

                IReadOnlyList<MedicationPlanRecord> plans = await ctx.Scope
                    .QueryMedicationPlansAsync(startDate, endDate, activeOnly, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordMedicationPlans(plans);

                IEnumerable<MedicationPlanRecord> filtered = plans;
                if (keywords is { Length: > 0 })
                {
                    string[] needles = [.. keywords.Where(static k => !string.IsNullOrWhiteSpace(k)).Select(NameKeyFolder.ToLowerInvariantFast)];
                    filtered = plans.Where(p => Array.Exists(needles, n =>
                        NameKeyFolder.ToLowerInvariantFast(p.DisplayName).Contains(n, StringComparison.Ordinal)
                        || NameKeyFolder.ToLowerInvariantFast(p.CanonicalGenericEn).Contains(n, StringComparison.Ordinal)));
                }

                return filtered.Select(p => new
                {
                    Rid = $"med:{p.PlanId:D}",
                    ConceptKey = p.ConceptKey,
                    DisplayName = ctx.PiiScrubber.Scrub(p.DisplayName, ctx.KnownPatientNames),
                    DoseAmount = p.DoseAmountText,
                    DoseUnit = p.DoseUnitUcum,
                    Status = p.LifecycleStatus,
                    StartedDate = p.StartedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    EndedDate = p.EndedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    StopReason = p.StopReason is null ? null : ctx.PiiScrubber.Scrub(p.StopReason, ctx.KnownPatientNames),
                    p.LabInterferenceTags,
                }).ToList();
            },
            name: "query_medications",
            description: "Queries medication and supplement plans ('plan' for active courses in window; 'history' for full start/titration/stop chronology).");

    private static AIFunction CreateQueryTemporalEventsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string? anchorSeriesOrEvent = null, string? start = null, string? end = null, int? windowDays = null, string[]? eventKinds = null, CancellationToken ct = default) =>
            {
                DateOnly? startDate = ParseOptionalLocalDate(start);
                DateOnly? endDate = ParseOptionalLocalDate(end);
                if (!startDate.HasValue && !endDate.HasValue && windowDays is int wd and > 0)
                {
                    DateOnly today = DateOnly.FromDateTime(ctx.TimeProvider.GetUtcNow().UtcDateTime);
                    startDate = today.AddDays(-Math.Min(wd, 3650));
                    endDate = today;
                }

                SwapIfInverted(ref startDate, ref endDate);
                IReadOnlyList<TimelineEventRecord> events = await ctx.Scope
                    .QueryTimelineEventsAsync(startDate, endDate, eventKinds, 100, ct)
                    .ConfigureAwait(false);

                IEnumerable<TimelineEventRecord> filtered = string.IsNullOrWhiteSpace(anchorSeriesOrEvent)
                    ? events
                    : events.Where(e => e.SeriesOrConceptKey.Contains(anchorSeriesOrEvent, StringComparison.OrdinalIgnoreCase));

                return filtered.Select(e => new
                {
                    EventId = e.EventId.ToString("D"),
                    Date = e.EventDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Kind = e.EventKind,
                    SeriesOrConcept = e.SeriesOrConceptKey,
                    Polarity = e.Polarity,
                    Headline = ctx.PiiScrubber.Scrub(e.HeadlineScrubbed, ctx.KnownPatientNames),
                    SourceRid = e.SourceRid,
                }).ToList();
            },
            name: "query_temporal_events",
            description: "Queries cross-modal clinical_timeline_events (medication starts/stops, diagnoses, symptom episodes, critical/RCV shifts) within a date window.");

    private static AIFunction CreateQueryClinicalDocumentsFlatTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string[]? keywords = null, string[]? documentIds = null, string? start = null, string? end = null, CancellationToken ct = default) =>
            {
                IReadOnlyList<ClinicalDocumentRecord> docs = await ctx.Scope.GetClinicalDocumentsAsync(100, ct).ConfigureAwait(false);
                ctx.Ledger.RecordDocuments(docs);

                DateOnly? startDate = ParseOptionalLocalDate(start);
                DateOnly? endDate = ParseOptionalLocalDate(end);
                SwapIfInverted(ref startDate, ref endDate);

                return FilterDocuments(docs, keywords, documentIds, startDate, endDate).Select(d => new
                {
                    DocumentRid = $"doc:{d.DocumentId:D}",
                    UploadedDate = DateOnly.FromDateTime((d.SpecimenOrExamAtUtc ?? d.ReportedAtUtc ?? d.IngestedAtUtc).UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    MimeType = d.MimeType,
                    Language = d.LanguageTag,
                    Excerpt = ClinicalTurnLedger.FormatScrubbedDocumentExcerpt(d.ExtractedRedactedText, ctx.PiiScrubber, ctx.KnownPatientNames, extractedHeaderDob: d.ExtractedHeaderDob),
                }).ToList();
            },
            name: "query_clinical_documents",
            description: "Queries verified clinical document narrative excerpts (imaging, specialist notes, pathology) filtered by keywords, document_ids, or date window.");

    private static AIFunction CreateComputeSeriesComparisonTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string seriesId, string windowAStart, string windowAEnd, string windowBStart, string windowBEnd, CancellationToken ct) =>
            {
                DateOnly? a0 = ParseOptionalLocalDate(windowAStart);
                DateOnly? a1 = ParseOptionalLocalDate(windowAEnd);
                DateOnly? b0 = ParseOptionalLocalDate(windowBStart);
                DateOnly? b1 = ParseOptionalLocalDate(windowBEnd);
                if (!a0.HasValue || !a1.HasValue || !b0.HasValue || !b1.HasValue || string.IsNullOrWhiteSpace(seriesId))
                {
                    return (object)new { Error = "INVALID_ARGUMENTS", Message = "seriesId and YYYY-MM-DD bounds for both windows are required." };
                }

                IReadOnlyList<ActiveSeriesObservationRecord> rows = await ctx.Scope
                    .QueryActiveSeriesObservationsAsync([seriesId.Trim()], null, null, int.MaxValue, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordActiveSeriesObservations(rows);
                List<SeriesDataPoint> pts = ToSeriesDataPoints(rows);
                SeriesComparisonResult cmp = CohortComparisonCalculator.CompareWindows(seriesId.Trim(), pts, a0.Value, a1.Value, b0.Value, b1.Value);

                string provId = MintProvenanceId($"cmp|{seriesId}|{a0:O}..{a1:O}|{b0:O}..{b1:O}|{cmp.MedianDelta}");
                ctx.Ledger.RecordCalculation(provId, $"SeriesComparison({seriesId}, Delta={FormatInvariant(cmp.MedianDelta)} {cmp.CanonicalUnitUcum}, RCV={cmp.RcvEvaluation.Classification})");

                return new
                {
                    CalculationProvenanceId = provId,
                    Comparison = cmp,
                };
            },
            name: "compute_series_comparison",
            description: "Trusted C# cohort comparison tool computing exact count, mean, median, min, max, IQR, delta, relative shift, and qualified RCV between two date windows for a series_id.");

    private static AIFunction CreateCodeExecSandboxTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string code, CancellationToken ct) =>
            {
                IReadOnlyList<ActiveSeriesObservationRecord> rows = await ctx.Scope
                    .QueryActiveSeriesObservationsAsync(null, null, null, 200, ct)
                    .ConfigureAwait(false);
                ctx.Ledger.RecordActiveSeriesObservations(rows);
                var detachedRows = rows.Select(r => new
                {
                    rid = $"obs:{r.ObservationId:D}",
                    series_id = r.SeriesId,
                    date = r.LocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    value = r.CanonicalValue,
                    unit = r.CanonicalUnitUcum,
                    comparator = r.Comparator,
                    polarity = r.AssertionPolarity,
                }).ToList();

                SandboxExecutionResult exec = await DeterministicJsSandbox.ExecuteAsync(code, detachedRows, null, ct).ConfigureAwait(false);
                return new
                {
                    exec.ExitCode,
                    exec.Output,
                    exec.Truncated,
                    exec.TrustTag,
                    Notice = "Exploratory scratchpad output only (exploratory_untrusted); cite primary obs: records or compute_series_comparison provenance in clinical conclusions.",
                };
            },
            name: "code_exec",
            description: "Executes bounded exploratory JavaScript over frozen primary data rows (globalThis.data). Outputs are tagged exploratory_untrusted and never mint clinical provenance IDs.");

    private static List<SeriesDataPoint> ToSeriesDataPoints(IReadOnlyList<ActiveSeriesObservationRecord> rows) =>
        rows
            .Where(static o => o.CanonicalValue.HasValue)
            .Select(static o => new SeriesDataPoint(
                $"obs:{o.ObservationId:D}", o.LocalDate, o.ObservedAtUtc, o.CanonicalValue!.Value,
                o.CanonicalUnitUcum, o.Comparator, o.CanonicalRefLow, o.CanonicalRefHigh, o.MethodEquivalenceKey))
            .ToList();

    private static IEnumerable<ClinicalDocumentRecord> FilterDocuments(
        IReadOnlyList<ClinicalDocumentRecord> docs,
        string[]? keywords,
        string[]? documentIds,
        DateOnly? startDate,
        DateOnly? endDate)
    {
        IEnumerable<ClinicalDocumentRecord> q = docs;
        if (documentIds is { Length: > 0 })
        {
            HashSet<string> idSet = new(
                documentIds.Select(static id =>
                {
                    if (id.StartsWith("doc:", StringComparison.OrdinalIgnoreCase) || id.StartsWith("doc-", StringComparison.OrdinalIgnoreCase))
                    {
                        return id[4..];
                    }

                    return id;
                }),
                StringComparer.OrdinalIgnoreCase);
            q = q.Where(d => idSet.Contains(d.DocumentId.ToString("D")));
        }

        if (startDate is DateOnly sd)
        {
            q = q.Where(d => DateOnly.FromDateTime((d.SpecimenOrExamAtUtc ?? d.ReportedAtUtc ?? d.IngestedAtUtc).UtcDateTime) >= sd);
        }

        if (endDate is DateOnly ed)
        {
            q = q.Where(d => DateOnly.FromDateTime((d.SpecimenOrExamAtUtc ?? d.ReportedAtUtc ?? d.IngestedAtUtc).UtcDateTime) <= ed);
        }

        if (keywords is { Length: > 0 })
        {
            q = q.Where(d => Array.Exists(keywords, k => !string.IsNullOrWhiteSpace(k) && (d.ExtractedRedactedText ?? string.Empty).Contains(k, StringComparison.OrdinalIgnoreCase)));
        }

        return q;
    }

    private static DateOnly? ParseOptionalLocalDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string s = raw.Trim();
        if (s.Length >= 10 && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d))
        {
            return d;
        }

        return null;
    }

    private static void SwapIfInverted(ref DateOnly? start, ref DateOnly? end)
    {
        if (start is DateOnly s && end is DateOnly e && e < s)
        {
            start = e;
            end = s;
        }
    }

    private static int ResolvePatientAgeYears(ClinicalScopedToolContext ctx)
    {
        if (ctx.Ledger.LatestPatientProfile is not { } p)
        {
            return 30;
        }

        return p.GetCurrentAge(ctx.TimeProvider).Years;
    }

    private static string MintProvenanceId(string seed)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(seed), hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x70);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16]).ToString("D");
    }
}
