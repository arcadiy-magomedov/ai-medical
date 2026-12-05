using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Longitudinal;

namespace AiMedical.ClinicalEngine.Longitudinal;

/// <summary>
/// Deterministic window-to-window series cohort comparator backing the <c>compute_series_comparison</c> tool (<c>SPEC-11</c> Section 2.3).
/// </summary>
public static class CohortComparisonCalculator
{
    /// <summary>
    /// Compares uncensored points in <c>[baselineStart, baselineEnd]</c> against <c>[followupStart, followupEnd]</c>.
    /// </summary>
    /// <param name="seriesId">Canonical <c>series_id</c>.</param>
    /// <param name="points">All series points.</param>
    /// <param name="baselineStart">Inclusive baseline start date.</param>
    /// <param name="baselineEnd">Inclusive baseline end date.</param>
    /// <param name="followupStart">Inclusive follow-up start date.</param>
    /// <param name="followupEnd">Inclusive follow-up end date.</param>
    /// <param name="bundle">Optional terminology bundle.</param>
    /// <returns>Deterministic <see cref="SeriesComparisonResult"/>.</returns>
    public static SeriesComparisonResult CompareWindows(
        string seriesId,
        IReadOnlyList<SeriesDataPoint> points,
        DateOnly baselineStart,
        DateOnly baselineEnd,
        DateOnly followupStart,
        DateOnly followupEnd,
        TerminologyBundle? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(seriesId);
        ArgumentNullException.ThrowIfNull(points);

        string unit = points.Count > 0 ? points[^1].CanonicalUnitUcum : string.Empty;
        List<SeriesDataPoint> winA = FilterWindow(points, baselineStart, baselineEnd);
        List<SeriesDataPoint> winB = FilterWindow(points, followupStart, followupEnd);

        CohortComparisonWindow summaryA = SummarizeWindow(baselineStart, baselineEnd, winA);
        CohortComparisonWindow summaryB = SummarizeWindow(followupStart, followupEnd, winB);

        bool methodChanged = DetectCrossWindowMethodChange(winA, winB);
        bool rangesDiffer = TheilSenTrendCalculator.DetectRangesDiffer([.. winA, .. winB]);

        if (summaryA.Median is not decimal medA || summaryB.Median is not decimal medB)
        {
            RcvEvaluationResult insuff = RcvCalculator.EvaluateLatestShift(seriesId, [], isTargetedSingleMarker: true, bundle);
            return new SeriesComparisonResult(seriesId, unit, summaryA, summaryB, null, null, insuff, methodChanged, rangesDiffer);
        }

        decimal delta = DecimalMath.Round(medB - medA, 4);
        decimal? relShift = medA != 0m ? DecimalMath.Round((medB - medA) / decimal.Abs(medA), 4) : null;

        SeriesDataPoint syntheticA = BuildSyntheticMedianPoint(winA, medA, unit, methodChanged ? "method_a" : winA[^1].MethodEquivalenceKey);
        SeriesDataPoint syntheticB = BuildSyntheticMedianPoint(winB, medB, unit, methodChanged ? "method_b" : winB[^1].MethodEquivalenceKey);
        RcvEvaluationResult rcv = RcvCalculator.EvaluatePair(seriesId, syntheticA, syntheticB, isTargetedSingleMarker: true, bundle: bundle);

        return new SeriesComparisonResult(
            SeriesId: seriesId,
            CanonicalUnitUcum: unit,
            BaselineWindow: summaryA,
            FollowupWindow: summaryB,
            MedianDelta: delta,
            RelativeMedianShiftFraction: relShift,
            RcvEvaluation: rcv,
            MethodChangedAcrossWindows: methodChanged,
            RangesDiffer: rangesDiffer);
    }

    private static List<SeriesDataPoint> FilterWindow(IReadOnlyList<SeriesDataPoint> points, DateOnly start, DateOnly end) =>
    [
        .. points
            .Where(p => string.IsNullOrEmpty(p.Comparator) && p.LocalDate >= start && p.LocalDate <= end)
            .OrderBy(static p => p.LocalDate)
            .ThenBy(static p => p.ObservedAtUtc),
    ];

    private static CohortComparisonWindow SummarizeWindow(DateOnly start, DateOnly end, List<SeriesDataPoint> windowPoints)
    {
        if (windowPoints.Count == 0)
        {
            return new CohortComparisonWindow(start, end, 0, null, null, null, null, null, null);
        }

        List<decimal> sorted = [.. windowPoints.Select(static p => p.CanonicalValue)];
        sorted.Sort();

        return new CohortComparisonWindow(
            StartDate: start,
            EndDate: end,
            PointCount: sorted.Count,
            Median: DecimalMath.Round(TheilSenTrendCalculator.PercentileSorted(sorted, 0.50m), 4),
            Mean: DecimalMath.Round(sorted.Average(), 4),
            Min: DecimalMath.Round(sorted[0], 4),
            Max: DecimalMath.Round(sorted[^1], 4),
            IqrLow: DecimalMath.Round(TheilSenTrendCalculator.PercentileSorted(sorted, 0.25m), 4),
            IqrHigh: DecimalMath.Round(TheilSenTrendCalculator.PercentileSorted(sorted, 0.75m), 4));
    }

    private static bool DetectCrossWindowMethodChange(List<SeriesDataPoint> winA, List<SeriesDataPoint> winB)
    {
        if (winA.Count == 0 || winB.Count == 0)
        {
            return false;
        }

        HashSet<string> methodsA = new(winA.Select(static p => p.MethodEquivalenceKey), StringComparer.Ordinal);
        return winB.Any(p => !methodsA.Contains(p.MethodEquivalenceKey));
    }

    private static SeriesDataPoint BuildSyntheticMedianPoint(List<SeriesDataPoint> win, decimal med, string unit, string methodKey) =>
        new(
            ObservationRid: win[^1].ObservationRid,
            LocalDate: win[^1].LocalDate,
            ObservedAtUtc: win[^1].ObservedAtUtc,
            CanonicalValue: med,
            CanonicalUnitUcum: unit,
            Comparator: string.Empty,
            CanonicalRefLow: win[^1].CanonicalRefLow,
            CanonicalRefHigh: win[^1].CanonicalRefHigh,
            MethodEquivalenceKey: methodKey);
}
