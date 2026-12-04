using AiMedical.ClinicalEngine.Internal;
using AiMedical.Domain.Longitudinal;

namespace AiMedical.ClinicalEngine.Longitudinal;

/// <summary>
/// Finite-sample <c>Theil-Sen</c> median pairwise slope estimator ($n \ge 4$, span $\ge 30$ days),
/// interquartile slope spread, endpoint-influence guard, and trajectory shape classifier (<c>SPEC-10</c> Part B.4 <c>M5</c>).
/// </summary>
public static class TheilSenTrendCalculator
{
    private const int MinPointsForSlope = 4;
    private const int MinSpanDaysForSlope = 30;

    /// <summary>
    /// Computes trajectory shape, <c>ranges_differ</c> warning, and guarded <c>Theil-Sen</c> velocity.
    /// </summary>
    /// <param name="points">Chronological series observations.</param>
    /// <param name="positiveBaselineOrSetpoint">Optional positive baseline or setpoint for annualized % velocity.</param>
    /// <returns>Deterministic <see cref="TheilSenTrendResult"/>.</returns>
    public static TheilSenTrendResult Evaluate(
        IReadOnlyList<SeriesDataPoint> points,
        decimal? positiveBaselineOrSetpoint = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        bool rangesDiffer = DetectRangesDiffer(points);

        List<(DateOnly Date, decimal Value)> daily = ElectUncensoredDailyPoints(points);
        if (daily.Count < 2)
        {
            return new TheilSenTrendResult(TrajectoryShapeKind.InsufficientPoints, daily.Count, 0, null, null, null, null, false, rangesDiffer);
        }

        int spanDays = daily[^1].Date.DayNumber - daily[0].Date.DayNumber;
        TrajectoryShapeKind shape = ClassifyTrajectoryShape(daily);

        if (daily.Count < MinPointsForSlope || spanDays < MinSpanDaysForSlope)
        {
            return new TheilSenTrendResult(shape, daily.Count, spanDays, null, null, null, null, false, rangesDiffer);
        }

        (decimal median30d, decimal p25, decimal p75) = ComputePairwiseSlopeDistribution(daily);
        decimal refDenom = positiveBaselineOrSetpoint is > 0m ? positiveBaselineOrSetpoint.Value : daily[0].Value;
        decimal? pctPerYear = refDenom > 0m
            ? DecimalMath.Round(((median30d * 12.175m) / refDenom) * 100m, 2)
            : null;
        bool influential = IsEndpointInfluential(daily, median30d);

        return new TheilSenTrendResult(
            Shape: shape,
            ElectedDailyPointCount: daily.Count,
            SpanDays: spanDays,
            SlopePer30Days: DecimalMath.Round(median30d, 4),
            SlopeP25Per30Days: DecimalMath.Round(p25, 4),
            SlopeP75Per30Days: DecimalMath.Round(p75, 4),
            PercentPerYear: pctPerYear,
            EndpointInfluential: influential,
            RangesDiffer: rangesDiffer);
    }

    internal static bool DetectRangesDiffer(IReadOnlyList<SeriesDataPoint> points)
    {
        SeriesDataPoint? firstWithBounds = points.FirstOrDefault(static p => p.CanonicalRefLow.HasValue || p.CanonicalRefHigh.HasValue);
        if (firstWithBounds is null)
        {
            return false;
        }

        foreach (SeriesDataPoint p in points)
        {
            if (!p.CanonicalRefLow.HasValue && !p.CanonicalRefHigh.HasValue)
            {
                continue;
            }

            if (p.CanonicalRefLow != firstWithBounds.CanonicalRefLow || p.CanonicalRefHigh != firstWithBounds.CanonicalRefHigh)
            {
                return true;
            }
        }

        return false;
    }

    private static List<(DateOnly Date, decimal Value)> ElectUncensoredDailyPoints(IReadOnlyList<SeriesDataPoint> points) =>
        points
            .Where(static p => string.IsNullOrEmpty(p.Comparator))
            .GroupBy(static p => p.LocalDate)
            .OrderBy(static g => g.Key)
            .Select(static g => (g.Key, SetpointCalculator.MedianOf([.. g.Select(static x => x.CanonicalValue)])))
            .ToList();

    private static (decimal Median, decimal P25, decimal P75) ComputePairwiseSlopeDistribution(List<(DateOnly Date, decimal Value)> daily)
    {
        List<decimal> slopes30d = [];
        for (int i = 0; i < daily.Count - 1; i++)
        {
            for (int j = i + 1; j < daily.Count; j++)
            {
                int dt = daily[j].Date.DayNumber - daily[i].Date.DayNumber;
                if (dt > 0)
                {
                    slopes30d.Add(((daily[j].Value - daily[i].Value) / dt) * 30m);
                }
            }
        }

        slopes30d.Sort();
        return (PercentileSorted(slopes30d, 0.50m), PercentileSorted(slopes30d, 0.25m), PercentileSorted(slopes30d, 0.75m));
    }

    /// <summary>
    /// Computes the linear-interpolated quantile <paramref name="q"/> in <c>[0, 1]</c> over a pre-sorted list.
    /// </summary>
    public static decimal PercentileSorted(IReadOnlyList<decimal> sorted, decimal q)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        if (sorted.Count == 0)
        {
            return 0m;
        }

        if (sorted.Count == 1)
        {
            return sorted[0];
        }

        decimal pos = q * (sorted.Count - 1);
        int lo = (int)decimal.Floor(pos);
        int hi = (int)decimal.Ceiling(pos);
        if (lo == hi)
        {
            return sorted[lo];
        }

        decimal frac = pos - lo;
        return sorted[lo] + ((sorted[hi] - sorted[lo]) * frac);
    }

    private static bool IsEndpointInfluential(List<(DateOnly Date, decimal Value)> daily, decimal fullSlope)
    {
        if (daily.Count < 4 || decimal.Abs(fullSlope) < 0.0001m)
        {
            return false;
        }

        (decimal withoutFirst, _, _) = ComputePairwiseSlopeDistribution(daily.GetRange(1, daily.Count - 1));
        (decimal withoutLast, _, _) = ComputePairwiseSlopeDistribution(daily.GetRange(0, daily.Count - 1));
        return FlipsOrHalves(fullSlope, withoutFirst) || FlipsOrHalves(fullSlope, withoutLast);
    }

    private static bool FlipsOrHalves(decimal full, decimal sub) =>
        (full * sub) < 0m || decimal.Abs(sub) < (decimal.Abs(full) * 0.5m);

    private static TrajectoryShapeKind ClassifyTrajectoryShape(List<(DateOnly Date, decimal Value)> daily)
    {
        decimal minV = daily.Min(static p => p.Value);
        decimal maxV = daily.Max(static p => p.Value);
        decimal scale = decimal.Max(0.0001m, decimal.Abs(daily[0].Value));
        if ((maxV - minV) / scale < 0.03m)
        {
            return TrajectoryShapeKind.Stable;
        }

        bool nonDec = true;
        bool nonInc = true;
        for (int i = 1; i < daily.Count; i++)
        {
            decimal diff = daily[i].Value - daily[i - 1].Value;
            if (diff < -(scale * 0.01m))
            {
                nonDec = false;
            }

            if (diff > (scale * 0.01m))
            {
                nonInc = false;
            }
        }

        if (nonDec && daily[^1].Value > daily[0].Value)
        {
            return TrajectoryShapeKind.MonotonicRise;
        }

        if (nonInc && daily[^1].Value < daily[0].Value)
        {
            return TrajectoryShapeKind.MonotonicFall;
        }

        return ClassifyInteriorExtrema(daily, minV, maxV);
    }

    private static TrajectoryShapeKind ClassifyInteriorExtrema(List<(DateOnly Date, decimal Value)> daily, decimal minV, decimal maxV)
    {
        int maxIdx = daily.FindIndex(p => p.Value == maxV);
        if (maxIdx > 0 && maxIdx < daily.Count - 1 && daily[^1].Value < maxV)
        {
            return TrajectoryShapeKind.HumpRecovery;
        }

        int minIdx = daily.FindIndex(p => p.Value == minV);
        if (minIdx > 0 && minIdx < daily.Count - 1 && daily[^1].Value > minV)
        {
            return TrajectoryShapeKind.DipRecovery;
        }

        return TrajectoryShapeKind.Swing;
    }
}
