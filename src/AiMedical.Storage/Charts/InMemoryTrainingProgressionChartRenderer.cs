using System.Globalization;
using AiMedical.Domain.Ports;

namespace AiMedical.Storage.Charts;

/// <summary>
/// Pure-BCL deterministic in-memory PNG chart renderer implementing <see cref="ITrainingProgressionChartRenderer"/>
/// for Personal Trainer strength (<c>e1RM</c> / top-set load), weekly/session tonnage bars, bodyweight trend,
/// deload indicators, and pain-flag annotations with zero disk writes (ADR-007, ADR-009 &amp; ADR-010).
/// </summary>
public sealed class InMemoryTrainingProgressionChartRenderer : ITrainingProgressionChartRenderer
{
    private static readonly RgbaColor _canvasBg = new(248, 250, 252);
    private static readonly RgbaColor _tonnageBarColor = new(59, 130, 246, 145);
    private static readonly RgbaColor _deloadBarColor = new(20, 184, 166, 145);
    private static readonly RgbaColor _strengthCurveColor = new(15, 23, 42);
    private static readonly RgbaColor _strengthPointColor = new(37, 99, 235);
    private static readonly RgbaColor _bodyweightLineColor = new(124, 58, 237);
    private static readonly RgbaColor _painAlertColor = new(220, 38, 38);
    private static readonly RgbaColor _rightAxisColor = new(51, 65, 85);

    /// <inheritdoc />
    public Task<ReadOnlyMemory<byte>> RenderProgressionChartPngAsync(
        TrainingProgressionChartSpecDto spec,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Points is null)
        {
            throw new ArgumentException("Training progression Points must not be null.", nameof(spec));
        }

        ct.ThrowIfCancellationRequested();

        PngRasterCanvas canvas = new(spec.WidthPixels, spec.HeightPixels);
        canvas.Clear(_canvasBg);

        int plotLeft = Math.Max(104, spec.WidthPixels / 10);
        int plotRight = spec.WidthPixels - Math.Max(104, spec.WidthPixels / 10);
        const int plotTop = 108;
        int plotBottom = spec.HeightPixels - 96;
        int plotWidth = Math.Max(80, plotRight - plotLeft);
        int plotHeight = Math.Max(80, plotBottom - plotTop);

        string patternBadge = spec.MovementPattern.HasValue ? $" | {spec.MovementPattern.Value}" : string.Empty;
        InMemoryClinicalChartRenderer.DrawHeaderAndAxesChrome(
            canvas,
            spec.TitleLocalized,
            $"{spec.SubtitleLocalized} [{spec.ExerciseCode}{patternBadge}]",
            spec.XAxisLabelLocalized,
            spec.TonnageYAxisLabelLocalized,
            plotLeft,
            plotTop,
            plotWidth,
            plotHeight);

        List<TrainingProgressionPointDto> sorted = spec.Points.OrderBy(static p => p.PerformedAtUtc).ToList();
        (DateTimeOffset minTime, DateTimeOffset maxTime) = ResolveTimeBounds(sorted);

        decimal maxTonnage = sorted.Count > 0 ? sorted.Max(static p => p.TonnageKg) : 1000m;
        decimal tonnageCeiling = maxTonnage > 0m ? maxTonnage * 1.18m : 100m;

        InMemoryClinicalChartRenderer.DrawGridAndYAxisTicks(canvas, plotLeft, plotTop, plotWidth, plotHeight, 0m, tonnageCeiling);
        InMemoryClinicalChartRenderer.DrawXAxisDateTicks(canvas, plotLeft, plotBottom, plotWidth, minTime, maxTime, spec.LocaleTag);

        DrawTonnageBars(canvas, sorted, minTime, maxTime, tonnageCeiling, plotLeft, plotTop, plotWidth, plotHeight);
        DrawStrengthAndPainOverlay(canvas, spec, sorted, minTime, maxTime, plotLeft, plotRight, plotTop, plotWidth, plotHeight);
        DrawBodyweightOverlay(canvas, sorted, minTime, maxTime, plotLeft, plotTop, plotWidth, plotHeight);

        return Task.FromResult(canvas.EncodeToPng());
    }

    private static (DateTimeOffset MinTime, DateTimeOffset MaxTime) ResolveTimeBounds(List<TrainingProgressionPointDto> sorted)
    {
        DateTimeOffset minTime = sorted.Count > 0 ? sorted[0].PerformedAtUtc : new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset maxTime = sorted.Count > 0 ? sorted[^1].PerformedAtUtc : minTime.AddDays(28);
        return minTime == maxTime ? (minTime.AddDays(-7), maxTime.AddDays(7)) : (minTime, maxTime);
    }

    private static void DrawTonnageBars(
        PngRasterCanvas canvas,
        List<TrainingProgressionPointDto> sorted,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        decimal tonnageCeiling,
        int plotLeft,
        int plotTop,
        int plotWidth,
        int plotHeight)
    {
        int barWidth = Math.Clamp(plotWidth / Math.Max(8, sorted.Count * 3), 12, 44);
        int baselineY = InMemoryClinicalChartRenderer.MapValueY(0m, 0m, tonnageCeiling, plotTop, plotHeight);

        foreach (TrainingProgressionPointDto pt in sorted)
        {
            int centerX = InMemoryClinicalChartRenderer.MapTimeX(pt.PerformedAtUtc, minTime, maxTime, plotLeft, plotWidth);
            int topY = InMemoryClinicalChartRenderer.MapValueY(pt.TonnageKg, 0m, tonnageCeiling, plotTop, plotHeight);
            int barHeight = Math.Max(2, baselineY - topY);

            RgbaColor fill = pt.IsDeloadSession ? _deloadBarColor : _tonnageBarColor;
            canvas.FillRect(centerX - (barWidth / 2), topY, barWidth, barHeight, fill);

            if (pt.IsDeloadSession)
            {
                canvas.DrawTextCentered(centerX, Math.Max(plotTop + 4, topY - 14), "D", 1, _rightAxisColor);
            }
        }
    }

    private static void DrawStrengthAndPainOverlay(
        PngRasterCanvas canvas,
        TrainingProgressionChartSpecDto spec,
        List<TrainingProgressionPointDto> sorted,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        int plotLeft,
        int plotRight,
        int plotTop,
        int plotWidth,
        int plotHeight)
    {
        List<(DateTimeOffset Time, decimal Value, bool HasPain)> strengthSeries = [];
        foreach (TrainingProgressionPointDto pt in sorted)
        {
            decimal? metric = spec.SuppressOneRepMaxCurve
                ? pt.TopSetLoadKg
                : (pt.EstimatedOneRepMaxKg ?? pt.TopSetLoadKg);
            if (metric.HasValue)
            {
                strengthSeries.Add((pt.PerformedAtUtc, metric.Value, pt.HasPainFlag));
            }
        }

        if (strengthSeries.Count == 0)
        {
            foreach (TrainingProgressionPointDto pt in sorted.Where(static p => p.HasPainFlag))
            {
                int px = InMemoryClinicalChartRenderer.MapTimeX(pt.PerformedAtUtc, minTime, maxTime, plotLeft, plotWidth);
                canvas.FillDiamond(px, plotTop + 28, 8, _painAlertColor);
                canvas.DrawCircleRing(px, plotTop + 28, 12, 9, _painAlertColor);
            }

            return;
        }

        (decimal minS, decimal maxS) = InMemoryClinicalChartRenderer.ExpandNumericBounds(
            strengthSeries.Select(static s => s.Value).ToList());
        DrawRightStrengthAxis(canvas, plotRight, plotTop, plotHeight, minS, maxS, spec.StrengthYAxisLabelLocalized, spec.WidthPixels - plotRight - 8);

        for (int i = 1; i < strengthSeries.Count; i++)
        {
            int x0 = InMemoryClinicalChartRenderer.MapTimeX(strengthSeries[i - 1].Time, minTime, maxTime, plotLeft, plotWidth);
            int y0 = InMemoryClinicalChartRenderer.MapValueY(strengthSeries[i - 1].Value, minS, maxS, plotTop, plotHeight);
            int x1 = InMemoryClinicalChartRenderer.MapTimeX(strengthSeries[i].Time, minTime, maxTime, plotLeft, plotWidth);
            int y1 = InMemoryClinicalChartRenderer.MapValueY(strengthSeries[i].Value, minS, maxS, plotTop, plotHeight);
            canvas.DrawThickLine(x0, y0, x1, y1, 3, _strengthCurveColor);
        }

        foreach ((DateTimeOffset time, decimal val, bool hasPain) in strengthSeries)
        {
            int px = InMemoryClinicalChartRenderer.MapTimeX(time, minTime, maxTime, plotLeft, plotWidth);
            int py = InMemoryClinicalChartRenderer.MapValueY(val, minS, maxS, plotTop, plotHeight);
            if (hasPain)
            {
                canvas.FillDiamond(px, py, 8, _painAlertColor);
                canvas.DrawCircleRing(px, py, 12, 9, _painAlertColor);
                canvas.DrawTextCentered(px, Math.Max(plotTop + 4, py - 24), "!", 2, _painAlertColor);
            }
            else
            {
                canvas.FillCircle(px, py, 6, _strengthPointColor);
            }
        }
    }

    private static void DrawBodyweightOverlay(
        PngRasterCanvas canvas,
        List<TrainingProgressionPointDto> sorted,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        int plotLeft,
        int plotTop,
        int plotWidth,
        int plotHeight)
    {
        List<(DateTimeOffset Time, decimal Bw)> bwPoints = sorted
            .Where(static p => p.BodyweightKg.HasValue)
            .Select(static p => (p.PerformedAtUtc, p.BodyweightKg!.Value))
            .ToList();

        if (bwPoints.Count < 2)
        {
            return;
        }

        (decimal minBw, decimal maxBw) = InMemoryClinicalChartRenderer.ExpandNumericBounds(bwPoints.Select(static b => b.Bw).ToList());
        for (int i = 1; i < bwPoints.Count; i++)
        {
            int x0 = InMemoryClinicalChartRenderer.MapTimeX(bwPoints[i - 1].Time, minTime, maxTime, plotLeft, plotWidth);
            int y0 = InMemoryClinicalChartRenderer.MapValueY(bwPoints[i - 1].Bw, minBw, maxBw, plotTop, plotHeight);
            int x1 = InMemoryClinicalChartRenderer.MapTimeX(bwPoints[i].Time, minTime, maxTime, plotLeft, plotWidth);
            int y1 = InMemoryClinicalChartRenderer.MapValueY(bwPoints[i].Bw, minBw, maxBw, plotTop, plotHeight);
            canvas.DrawThickLine(x0, y0, x1, y1, 2, _bodyweightLineColor);
        }
    }

    private static void DrawRightStrengthAxis(
        PngRasterCanvas canvas,
        int plotRight,
        int plotTop,
        int plotHeight,
        decimal minS,
        decimal maxS,
        string? rightAxisLabel,
        int maxTickLabelWidth)
    {
        if (!string.IsNullOrWhiteSpace(rightAxisLabel))
        {
            canvas.DrawTextRightAligned(plotRight, plotTop - 22, rightAxisLabel, 1, _rightAxisColor, 260);
        }

        const int ticks = 4;
        for (int i = 0; i <= ticks; i++)
        {
            decimal frac = i / (decimal)ticks;
            decimal val = minS + ((maxS - minS) * frac);
            int py = InMemoryClinicalChartRenderer.MapValueY(val, minS, maxS, plotTop, plotHeight);
            string label = Math.Round(val, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);
            canvas.DrawText(plotRight + 8, py - 9, label, 2, _rightAxisColor, Math.Max(36, maxTickLabelWidth));
        }
    }
}
