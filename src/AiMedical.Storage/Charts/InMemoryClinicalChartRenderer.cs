using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;

namespace AiMedical.Storage.Charts;

/// <summary>
/// Pure-BCL deterministic in-memory PNG chart renderer implementing <see cref="IClinicalChartRenderer"/>
/// for longitudinal biomarkers and adult/pediatric anthropometric curves with zero disk writes (ADR-007).
/// </summary>
public sealed class InMemoryClinicalChartRenderer : IClinicalChartRenderer
{
    private static readonly RgbaColor _canvasBg = new(248, 250, 252);
    private static readonly RgbaColor _plotBg = new(255, 255, 255);
    private static readonly RgbaColor _gridColor = new(226, 232, 240);
    private static readonly RgbaColor _axisColor = new(100, 116, 139);
    private static readonly RgbaColor _titleColor = new(15, 23, 42);
    private static readonly RgbaColor _subtitleColor = new(71, 85, 105);
    private static readonly RgbaColor _refBandFill = new(16, 185, 129, 38);
    private static readonly RgbaColor _refBandEdge = new(5, 150, 105, 170);
    private static readonly RgbaColor _seriesLineColor = new(37, 99, 235);
    private static readonly RgbaColor _normalPointColor = new(16, 185, 129);
    private static readonly RgbaColor _warnPointColor = new(217, 119, 6);
    private static readonly RgbaColor _panicPointColor = new(220, 38, 38);
    private static readonly RgbaColor _percentileLineColor = new(148, 163, 184);
    private static readonly RgbaColor _percentileMedianColor = new(13, 148, 136);
    private static readonly RgbaColor _popBandMutedFill = new(148, 163, 184, 34);
    private static readonly RgbaColor _popBandMutedEdge = new(100, 116, 139, 130);
    private static readonly RgbaColor _setpointLineColor = new(4, 120, 87, 210);
    private static readonly RgbaColor _rcvRingColor = new(147, 51, 234);
    private static readonly RgbaColor _medStartColor = new(2, 132, 199);
    private static readonly RgbaColor _medStopColor = new(185, 28, 28);

    /// <inheritdoc />
    public Task<ReadOnlyMemory<byte>> RenderBiomarkerChartPngAsync(
        ClinicalBiomarkerChartSpecDto spec,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Points is null || spec.ReferenceBands is null)
        {
            throw new ArgumentException("Biomarker chart Points and ReferenceBands collections must not be null.", nameof(spec));
        }

        ct.ThrowIfCancellationRequested();

        PngRasterCanvas canvas = new(spec.WidthPixels, spec.HeightPixels);
        canvas.Clear(_canvasBg);

        int plotLeft = Math.Max(100, spec.WidthPixels / 10);
        int plotRight = spec.WidthPixels - Math.Max(48, spec.WidthPixels / 24);
        const int plotTop = 108;
        int plotBottom = spec.HeightPixels - 96;
        int plotWidth = Math.Max(60, plotRight - plotLeft);
        int plotHeight = Math.Max(60, plotBottom - plotTop);

        DrawHeaderAndAxesChrome(
            canvas,
            spec.TitleLocalized,
            $"{spec.SubtitleLocalized} [{spec.LoincCode.Value} | {spec.CanonicalUnit.Value}]",
            spec.XAxisLabelLocalized,
            spec.YAxisLabelLocalized,
            plotLeft,
            plotTop,
            plotWidth,
            plotHeight);

        List<ClinicalBiomarkerChartPointDto> sortedPoints = spec.Points.OrderBy(static p => p.ObservedAtUtc).ToList();
        (DateTimeOffset minTime, DateTimeOffset maxTime) = ResolveBiomarkerTimeBounds(sortedPoints, spec.ReferenceBands, spec.MedicationMarkers);
        (decimal minY, decimal maxY) = ResolveBiomarkerValueBounds(sortedPoints, spec.ReferenceBands, spec.PersonalSetpoint, spec.PersonalPrRiLow, spec.PersonalPrRiHigh);

        bool hasPrRi = spec.PersonalPrRiLow.HasValue || spec.PersonalPrRiHigh.HasValue || spec.PersonalSetpoint.HasValue;
        DrawGridAndYAxisTicks(canvas, plotLeft, plotTop, plotWidth, plotHeight, minY, maxY);
        DrawXAxisDateTicks(canvas, plotLeft, plotBottom, plotWidth, minTime, maxTime, spec.LocaleTag);
        DrawReferenceBands(canvas, spec.ReferenceBands, minTime, maxTime, minY, maxY, plotLeft, plotTop, plotBottom, plotWidth, plotHeight, muteForPersonalPrRi: hasPrRi);
        DrawPersonalPrRiOverlay(canvas, spec, minY, maxY, plotLeft, plotTop, plotBottom, plotWidth, plotHeight);
        DrawMedicationMarkers(canvas, spec.MedicationMarkers, minTime, maxTime, plotLeft, plotTop, plotBottom, plotWidth);
        DrawBiomarkerSeries(canvas, sortedPoints, spec.RcvExcursionTimestamps, minTime, maxTime, minY, maxY, plotLeft, plotTop, plotWidth, plotHeight);

        return Task.FromResult(canvas.EncodeToPng());
    }

    /// <inheritdoc />
    public Task<ReadOnlyMemory<byte>> RenderAnthropometricChartPngAsync(
        ClinicalAnthropometricChartSpecDto spec,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.PatientPoints is null || spec.ReferencePercentileCurves is null)
        {
            throw new ArgumentException("Anthropometric PatientPoints and ReferencePercentileCurves must not be null.", nameof(spec));
        }

        ct.ThrowIfCancellationRequested();

        PngRasterCanvas canvas = new(spec.WidthPixels, spec.HeightPixels);
        canvas.Clear(_canvasBg);

        int plotLeft = Math.Max(100, spec.WidthPixels / 10);
        int plotRight = spec.WidthPixels - Math.Max(56, spec.WidthPixels / 20);
        const int plotTop = 108;
        int plotBottom = spec.HeightPixels - 96;
        int plotWidth = Math.Max(60, plotRight - plotLeft);
        int plotHeight = Math.Max(60, plotBottom - plotTop);

        DrawHeaderAndAxesChrome(
            canvas,
            spec.TitleLocalized,
            $"{spec.SubtitleLocalized} [{spec.MetricUnit}]",
            spec.XAxisLabelLocalized,
            spec.YAxisLabelLocalized,
            plotLeft,
            plotTop,
            plotWidth,
            plotHeight);

        List<AnthropometricChartPointDto> sortedPatient = spec.PatientPoints.OrderBy(static p => p.MeasuredAtUtc).ToList();
        List<AnthropometricChartPointDto> allPoints =
        [
            .. sortedPatient,
            .. spec.ReferencePercentileCurves.SelectMany(static c => c.CurvePoints),
        ];

        (DateTimeOffset minTime, DateTimeOffset maxTime) = ResolveAnthropometricTimeBounds(allPoints);
        (decimal minY, decimal maxY) = ResolveAnthropometricValueBounds(allPoints);

        DrawGridAndYAxisTicks(canvas, plotLeft, plotTop, plotWidth, plotHeight, minY, maxY);
        DrawXAxisDateTicks(canvas, plotLeft, plotBottom, plotWidth, minTime, maxTime, spec.LocaleTag);
        DrawPercentileCurves(canvas, spec.ReferencePercentileCurves, minTime, maxTime, minY, maxY, plotLeft, plotTop, plotWidth, plotHeight);
        DrawAnthropometricPatientSeries(canvas, sortedPatient, minTime, maxTime, minY, maxY, plotLeft, plotTop, plotWidth, plotHeight);

        return Task.FromResult(canvas.EncodeToPng());
    }

    private static void DrawReferenceBands(
        PngRasterCanvas canvas,
        IReadOnlyList<ClinicalReferenceBandSegmentDto> bands,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        decimal minY,
        decimal maxY,
        int plotLeft,
        int plotTop,
        int plotBottom,
        int plotWidth,
        int plotHeight,
        bool muteForPersonalPrRi)
    {
        RgbaColor fill = muteForPersonalPrRi ? _popBandMutedFill : _refBandFill;
        RgbaColor edge = muteForPersonalPrRi ? _popBandMutedEdge : _refBandEdge;

        foreach (ClinicalReferenceBandSegmentDto band in bands)
        {
            int x1 = MapTimeX(band.FromUtc, minTime, maxTime, plotLeft, plotWidth);
            int x2 = MapTimeX(band.ToUtc, minTime, maxTime, plotLeft, plotWidth);
            if (x2 < x1)
            {
                (x1, x2) = (x2, x1);
            }

            int bandTop = band.High.HasValue ? MapValueY(band.High.Value, minY, maxY, plotTop, plotHeight) : plotTop;
            int bandBottom = band.Low.HasValue ? MapValueY(band.Low.Value, minY, maxY, plotTop, plotHeight) : plotBottom;

            if (bandBottom > bandTop && x2 > x1)
            {
                canvas.FillRect(x1, bandTop, x2 - x1, bandBottom - bandTop, fill);
            }

            if (band.High.HasValue)
            {
                canvas.DrawDashedHorizontalLine(x1, x2, bandTop, 8, 5, 2, edge);
            }

            if (band.Low.HasValue)
            {
                canvas.DrawDashedHorizontalLine(x1, x2, bandBottom, 8, 5, 2, edge);
            }

            if (!string.IsNullOrWhiteSpace(band.BandLabelLocalized))
            {
                canvas.DrawText(x1 + 6, Math.Max(plotTop + 4, bandTop + 4), band.BandLabelLocalized, 1, edge, Math.Max(40, x2 - x1 - 12));
            }
        }
    }

    private static void DrawPersonalPrRiOverlay(
        PngRasterCanvas canvas,
        ClinicalBiomarkerChartSpecDto spec,
        decimal minY,
        decimal maxY,
        int plotLeft,
        int plotTop,
        int plotBottom,
        int plotWidth,
        int plotHeight)
    {
        int x1 = plotLeft + 2;
        int x2 = plotLeft + plotWidth - 2;
        if (spec.PersonalPrRiLow.HasValue || spec.PersonalPrRiHigh.HasValue)
        {
            int top = spec.PersonalPrRiHigh.HasValue ? MapValueY(spec.PersonalPrRiHigh.Value, minY, maxY, plotTop, plotHeight) : plotTop;
            int bottom = spec.PersonalPrRiLow.HasValue ? MapValueY(spec.PersonalPrRiLow.Value, minY, maxY, plotTop, plotHeight) : plotBottom;
            if (bottom > top)
            {
                canvas.FillRect(x1, top, x2 - x1, bottom - top, _refBandFill);
            }
        }

        if (spec.PersonalSetpoint is decimal sp)
        {
            int sy = MapValueY(sp, minY, maxY, plotTop, plotHeight);
            canvas.DrawDashedHorizontalLine(x1, x2, sy, 10, 4, 2, _setpointLineColor);
            canvas.DrawText(x1 + 8, Math.Max(plotTop + 4, sy - 14), "Setpoint / prRI", 1, _setpointLineColor, Math.Max(60, plotWidth - 16));
        }
    }

    private static void DrawMedicationMarkers(
        PngRasterCanvas canvas,
        IReadOnlyList<ClinicalChartMedicationMarkerDto>? markers,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        int plotLeft,
        int plotTop,
        int plotBottom,
        int plotWidth)
    {
        if (markers is null || markers.Count == 0)
        {
            return;
        }

        foreach (ClinicalChartMedicationMarkerDto m in markers)
        {
            int mx = MapTimeX(m.EventAtUtc, minTime, maxTime, plotLeft, plotWidth);
            RgbaColor color = m.IsStop ? _medStopColor : _medStartColor;
            canvas.FillRect(mx - 1, Math.Max(plotTop + 2, plotBottom - 26), 2, 26, color);
            if (!string.IsNullOrWhiteSpace(m.Label))
            {
                canvas.DrawText(Math.Min(mx + 4, plotLeft + plotWidth - 72), plotBottom - 22, m.Label, 1, color, 80);
            }
        }
    }

    private static void DrawBiomarkerSeries(
        PngRasterCanvas canvas,
        List<ClinicalBiomarkerChartPointDto> sortedPoints,
        IReadOnlyList<DateTimeOffset>? rcvExcursions,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        decimal minY,
        decimal maxY,
        int plotLeft,
        int plotTop,
        int plotWidth,
        int plotHeight)
    {
        HashSet<DateTimeOffset>? rcvSet = rcvExcursions is { Count: > 0 } ? [.. rcvExcursions] : null;
        for (int i = 1; i < sortedPoints.Count; i++)
        {
            ClinicalBiomarkerChartPointDto prev = sortedPoints[i - 1];
            ClinicalBiomarkerChartPointDto curr = sortedPoints[i];
            if (prev.SeriesSegmentIndex != curr.SeriesSegmentIndex)
            {
                continue;
            }

            int x0 = MapTimeX(prev.ObservedAtUtc, minTime, maxTime, plotLeft, plotWidth);
            int y0 = MapValueY(prev.Value, minY, maxY, plotTop, plotHeight);
            int x1 = MapTimeX(curr.ObservedAtUtc, minTime, maxTime, plotLeft, plotWidth);
            int y1 = MapValueY(curr.Value, minY, maxY, plotTop, plotHeight);
            canvas.DrawThickLine(x0, y0, x1, y1, 3, _seriesLineColor);
        }

        foreach (ClinicalBiomarkerChartPointDto pt in sortedPoints)
        {
            int px = MapTimeX(pt.ObservedAtUtc, minTime, maxTime, plotLeft, plotWidth);
            int py = MapValueY(pt.Value, minY, maxY, plotTop, plotHeight);
            DrawBiomarkerMarker(canvas, px, py, pt.AbnormalClassification);
            if (rcvSet is not null && rcvSet.Contains(pt.ObservedAtUtc))
            {
                canvas.DrawCircleRing(px, py, 12, 10, _rcvRingColor);
            }
        }
    }

    private static void DrawPercentileCurves(
        PngRasterCanvas canvas,
        IReadOnlyList<GrowthPercentileCurveDto> curves,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        decimal minY,
        decimal maxY,
        int plotLeft,
        int plotTop,
        int plotWidth,
        int plotHeight)
    {
        foreach (GrowthPercentileCurveDto curve in curves)
        {
            List<AnthropometricChartPointDto> ordered = curve.CurvePoints.OrderBy(static p => p.MeasuredAtUtc).ToList();
            if (ordered.Count == 0)
            {
                continue;
            }

            RgbaColor curveColor = curve.PercentileRank == 50 ? _percentileMedianColor : _percentileLineColor;
            int lineWidth = curve.PercentileRank == 50 ? 2 : 1;

            for (int i = 1; i < ordered.Count; i++)
            {
                int x0 = MapTimeX(ordered[i - 1].MeasuredAtUtc, minTime, maxTime, plotLeft, plotWidth);
                int y0 = MapValueY(ordered[i - 1].Value, minY, maxY, plotTop, plotHeight);
                int x1 = MapTimeX(ordered[i].MeasuredAtUtc, minTime, maxTime, plotLeft, plotWidth);
                int y1 = MapValueY(ordered[i].Value, minY, maxY, plotTop, plotHeight);
                canvas.DrawThickLine(x0, y0, x1, y1, lineWidth, curveColor);
            }

            AnthropometricChartPointDto tail = ordered[^1];
            int labelX = MapTimeX(tail.MeasuredAtUtc, minTime, maxTime, plotLeft, plotWidth) + 6;
            int labelY = MapValueY(tail.Value, minY, maxY, plotTop, plotHeight) - 5;
            canvas.DrawText(Math.Min(labelX, canvas.Width - 42), labelY, curve.Label, 1, curveColor);
        }
    }

    private static void DrawAnthropometricPatientSeries(
        PngRasterCanvas canvas,
        List<AnthropometricChartPointDto> sortedPatient,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        decimal minY,
        decimal maxY,
        int plotLeft,
        int plotTop,
        int plotWidth,
        int plotHeight)
    {
        for (int i = 1; i < sortedPatient.Count; i++)
        {
            int x0 = MapTimeX(sortedPatient[i - 1].MeasuredAtUtc, minTime, maxTime, plotLeft, plotWidth);
            int y0 = MapValueY(sortedPatient[i - 1].Value, minY, maxY, plotTop, plotHeight);
            int x1 = MapTimeX(sortedPatient[i].MeasuredAtUtc, minTime, maxTime, plotLeft, plotWidth);
            int y1 = MapValueY(sortedPatient[i].Value, minY, maxY, plotTop, plotHeight);
            canvas.DrawThickLine(x0, y0, x1, y1, 3, _seriesLineColor);
        }

        foreach (AnthropometricChartPointDto pt in sortedPatient)
        {
            int px = MapTimeX(pt.MeasuredAtUtc, minTime, maxTime, plotLeft, plotWidth);
            int py = MapValueY(pt.Value, minY, maxY, plotTop, plotHeight);
            canvas.FillCircle(px, py, 6, _seriesLineColor);
            canvas.FillCircle(px, py, 3, _plotBg);
        }
    }

    internal static void DrawHeaderAndAxesChrome(
        PngRasterCanvas canvas,
        string title,
        string subtitle,
        string xAxisLabel,
        string yAxisLabel,
        int plotLeft,
        int plotTop,
        int plotWidth,
        int plotHeight)
    {
        int maxHeaderWidth = canvas.Width - 64;
        canvas.DrawText(32, 22, title, 3, _titleColor, maxHeaderWidth);
        canvas.DrawText(32, 62, subtitle, 2, _subtitleColor, maxHeaderWidth);
        canvas.DrawText(plotLeft, plotTop - 22, yAxisLabel, 1, _axisColor, plotWidth);

        canvas.FillRect(plotLeft, plotTop, plotWidth, plotHeight, _plotBg);
        canvas.DrawRectBorder(plotLeft, plotTop, plotWidth, plotHeight, 2, _axisColor);

        canvas.DrawTextCentered(
            plotLeft + (plotWidth / 2),
            plotTop + plotHeight + 52,
            xAxisLabel,
            2,
            _axisColor,
            plotWidth);
    }

    internal static void DrawGridAndYAxisTicks(
        PngRasterCanvas canvas,
        int plotLeft,
        int plotTop,
        int plotWidth,
        int plotHeight,
        decimal minY,
        decimal maxY)
    {
        const int tickCount = 5;
        for (int i = 0; i <= tickCount; i++)
        {
            decimal fraction = i / (decimal)tickCount;
            decimal tickVal = minY + ((maxY - minY) * fraction);
            int py = MapValueY(tickVal, minY, maxY, plotTop, plotHeight);

            if (i > 0 && i < tickCount)
            {
                canvas.FillRect(plotLeft + 2, py, plotWidth - 4, 1, _gridColor);
            }

            string label = Math.Round(tickVal, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);
            canvas.DrawTextRightAligned(plotLeft - 10, py - 9, label, 2, _axisColor, plotLeft - 14);
        }
    }

    internal static void DrawXAxisDateTicks(
        PngRasterCanvas canvas,
        int plotLeft,
        int plotBottom,
        int plotWidth,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        string? localeTag)
    {
        bool dayFirst = localeTag is not null
            && (localeTag.StartsWith("cs", StringComparison.OrdinalIgnoreCase)
                || localeTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase));
        string fmt = dayFirst ? "dd.MM.yy" : "yyyy-MM-dd";

        const int ticks = 4;
        long totalTicks = Math.Max(1L, maxTime.UtcTicks - minTime.UtcTicks);
        for (int i = 0; i <= ticks; i++)
        {
            long offset = (totalTicks * i) / ticks;
            DateTimeOffset dt = new(minTime.UtcTicks + offset, TimeSpan.Zero);
            int px = plotLeft + ((plotWidth * i) / ticks);
            canvas.FillRect(px, plotBottom, 2, 6, _axisColor);
            canvas.DrawTextCentered(px, plotBottom + 14, dt.UtcDateTime.ToString(fmt, CultureInfo.InvariantCulture), 2, _axisColor);
        }
    }

    internal static int MapTimeX(
        DateTimeOffset timestamp,
        DateTimeOffset minTime,
        DateTimeOffset maxTime,
        int plotLeft,
        int plotWidth)
    {
        long span = maxTime.UtcTicks - minTime.UtcTicks;
        if (span <= 0)
        {
            return plotLeft + (plotWidth / 2);
        }

        double ratio = Math.Clamp((double)(timestamp.UtcTicks - minTime.UtcTicks) / span, 0.0, 1.0);
        int innerMargin = Math.Min(24, plotWidth / 12);
        int usableWidth = Math.Max(1, plotWidth - (innerMargin * 2));
        return plotLeft + innerMargin + (int)Math.Round(ratio * usableWidth);
    }

    internal static int MapValueY(
        decimal value,
        decimal minY,
        decimal maxY,
        int plotTop,
        int plotHeight)
    {
        decimal span = maxY - minY;
        if (span <= 0m)
        {
            return plotTop + (plotHeight / 2);
        }

        decimal clamped = Math.Clamp((value - minY) / span, 0m, 1m);
        int innerPad = Math.Min(16, plotHeight / 14);
        int usableHeight = Math.Max(1, plotHeight - (innerPad * 2));
        return plotTop + innerPad + (int)Math.Round((1m - clamped) * usableHeight, 0, MidpointRounding.AwayFromZero);
    }

    private static void DrawBiomarkerMarker(
        PngRasterCanvas canvas,
        int px,
        int py,
        LabAbnormalityClassification flag)
    {
        switch (flag)
        {
            case LabAbnormalityClassification.CriticalPanicHigh:
            case LabAbnormalityClassification.CriticalPanicLow:
                canvas.FillDiamond(px, py, 9, _panicPointColor);
                canvas.DrawCircleRing(px, py, 12, 10, _panicPointColor);
                break;

            case LabAbnormalityClassification.High:
            case LabAbnormalityClassification.Low:
            case LabAbnormalityClassification.AbnormalQualitative:
                canvas.FillCircle(px, py, 7, _warnPointColor);
                canvas.FillCircle(px, py, 3, _plotBg);
                break;

            default:
                canvas.FillCircle(px, py, 6, _normalPointColor);
                break;
        }
    }

    private static (DateTimeOffset MinTime, DateTimeOffset MaxTime) ResolveBiomarkerTimeBounds(
        List<ClinicalBiomarkerChartPointDto> points,
        IReadOnlyList<ClinicalReferenceBandSegmentDto> bands,
        IReadOnlyList<ClinicalChartMedicationMarkerDto>? medMarkers)
    {
        List<DateTimeOffset> times = [.. points.Select(static p => p.ObservedAtUtc)];
        foreach (ClinicalReferenceBandSegmentDto b in bands)
        {
            times.Add(b.FromUtc);
            times.Add(b.ToUtc);
        }

        if (medMarkers is not null)
        {
            foreach (ClinicalChartMedicationMarkerDto m in medMarkers)
            {
                times.Add(m.EventAtUtc);
            }
        }

        if (times.Count == 0)
        {
            DateTimeOffset epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return (epoch, epoch.AddDays(30));
        }

        DateTimeOffset min = times.Min();
        DateTimeOffset max = times.Max();
        return min == max ? (min.AddDays(-7), max.AddDays(7)) : (min, max);
    }

    private static (decimal MinY, decimal MaxY) ResolveBiomarkerValueBounds(
        List<ClinicalBiomarkerChartPointDto> points,
        IReadOnlyList<ClinicalReferenceBandSegmentDto> bands,
        decimal? personalSetpoint,
        decimal? personalLow,
        decimal? personalHigh)
    {
        List<decimal> values = [.. points.Select(static p => p.Value)];
        foreach (ClinicalReferenceBandSegmentDto b in bands)
        {
            if (b.Low.HasValue)
            {
                values.Add(b.Low.Value);
            }

            if (b.High.HasValue)
            {
                values.Add(b.High.Value);
            }
        }

        if (personalSetpoint.HasValue)
        {
            values.Add(personalSetpoint.Value);
        }

        if (personalLow.HasValue)
        {
            values.Add(personalLow.Value);
        }

        if (personalHigh.HasValue)
        {
            values.Add(personalHigh.Value);
        }

        return ExpandNumericBounds(values);
    }

    private static (DateTimeOffset MinTime, DateTimeOffset MaxTime) ResolveAnthropometricTimeBounds(
        List<AnthropometricChartPointDto> points)
    {
        if (points.Count == 0)
        {
            DateTimeOffset epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return (epoch, epoch.AddDays(30));
        }

        DateTimeOffset min = points.Min(static p => p.MeasuredAtUtc);
        DateTimeOffset max = points.Max(static p => p.MeasuredAtUtc);
        return min == max ? (min.AddDays(-7), max.AddDays(7)) : (min, max);
    }

    private static (decimal MinY, decimal MaxY) ResolveAnthropometricValueBounds(
        List<AnthropometricChartPointDto> points) =>
        ExpandNumericBounds(points.Select(static p => p.Value).ToList());

    internal static (decimal MinY, decimal MaxY) ExpandNumericBounds(List<decimal> values)
    {
        if (values.Count == 0)
        {
            return (0m, 100m);
        }

        decimal min = values.Min();
        decimal max = values.Max();
        if (min == max)
        {
            decimal pad = Math.Max(1m, Math.Abs(min) * 0.1m);
            return (min - pad, max + pad);
        }

        decimal margin = (max - min) * 0.12m;
        return (min - margin, max + margin);
    }
}
