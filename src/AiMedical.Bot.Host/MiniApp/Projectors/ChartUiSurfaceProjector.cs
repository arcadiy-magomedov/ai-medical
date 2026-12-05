using System.Globalization;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Localization;

namespace AiMedical.Bot.Host.MiniApp.Projectors;

/// <summary>
/// 100% deterministic C# projector building <see cref="UiSurfaceSpecDto"/> (<c>timeseries_chart</c>)
/// from exact-<see cref="decimal"/> <see cref="ClinicalBiomarkerChartSpecDto"/> and <see cref="TrainingProgressionChartSpecDto"/> specs (<c>SPEC-13</c> Section 3).
/// </summary>
internal static class ChartUiSurfaceProjector
{
    /// <summary>
    /// Projects a biomarker trend specification into an interactive <see cref="TimeSeriesChartBlockDto"/> surface.
    /// </summary>
    public static UiSurfaceSpecDto ProjectBiomarkerChart(ClinicalBiomarkerChartSpecDto spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        List<TimeSeriesChartPointItemDto> points = spec.Points
            .OrderBy(static p => p.ObservedAtUtc)
            .Select(static p => new TimeSeriesChartPointItemDto(
                TimestampIso: p.ObservedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ValueDecimalText: p.Value.ToString(CultureInfo.InvariantCulture),
                FlagCode: p.AbnormalClassification.ToString(),
                SegmentIndex: p.SeriesSegmentIndex))
            .ToList();

        List<TimeSeriesReferenceBandItemDto> bands = spec.ReferenceBands
            .Select(static b => new TimeSeriesReferenceBandItemDto(
                StartIso: b.FromUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                EndIso: b.ToUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                LowDecimalText: b.Low?.ToString(CultureInfo.InvariantCulture),
                HighDecimalText: b.High?.ToString(CultureInfo.InvariantCulture),
                Label: b.BandLabelLocalized ?? string.Empty))
            .ToList();

        List<TimeSeriesMarkerItemDto> markers = BuildBiomarkerMarkers(spec);
        var chart = new TimeSeriesChartBlockDto(
            BlockId: $"biomarker_{spec.LoincCode.Value}",
            SeriesKey: spec.LoincCode.Value,
            TitleLocalized: spec.TitleLocalized,
            SubtitleLocalized: spec.SubtitleLocalized,
            XAxisLabelLocalized: spec.XAxisLabelLocalized,
            YAxisLabelLocalized: spec.YAxisLabelLocalized,
            UnitLabel: spec.CanonicalUnit.Value,
            Points: points,
            ReferenceBands: bands,
            SetpointDecimalText: spec.PersonalSetpoint?.ToString(CultureInfo.InvariantCulture),
            PrRiLowDecimalText: spec.PersonalPrRiLow?.ToString(CultureInfo.InvariantCulture),
            PrRiHighDecimalText: spec.PersonalPrRiHigh?.ToString(CultureInfo.InvariantCulture),
            Markers: markers);

        string locale = LanguageMirroringService.NormalizeLocale(spec.LocaleTag);
        return new UiSurfaceSpecDto(
            Mode: UiSurfaceMode.DisplayAndTrack,
            PrimaryKind: UiPrimaryKind.TimeSeriesChart,
            TitleLocalized: spec.TitleLocalized,
            SubmitButtonLabelLocalized: LocalizeCloseLabel(locale),
            TimeSeriesChart: chart);
    }

    /// <summary>
    /// Projects a Personal Trainer progression specification into an interactive <see cref="TimeSeriesChartBlockDto"/> surface,
    /// honoring youth (<c>&lt; 18y</c>) <c>1RM</c> suppression (<c>ADR-010</c>).
    /// </summary>
    public static UiSurfaceSpecDto ProjectTrainingProgressionChart(TrainingProgressionChartSpecDto spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        List<TimeSeriesChartPointItemDto> points = spec.Points
            .OrderBy(static p => p.PerformedAtUtc)
            .Select(p => MapTrainingPoint(p, spec.SuppressOneRepMaxCurve))
            .ToList();

        string yAxis = !spec.SuppressOneRepMaxCurve && !string.IsNullOrWhiteSpace(spec.StrengthYAxisLabelLocalized)
            ? spec.StrengthYAxisLabelLocalized
            : spec.TonnageYAxisLabelLocalized;

        var chart = new TimeSeriesChartBlockDto(
            BlockId: $"trainer_prog_{spec.ExerciseCode}",
            SeriesKey: spec.ExerciseCode,
            TitleLocalized: spec.TitleLocalized,
            SubtitleLocalized: spec.SubtitleLocalized,
            XAxisLabelLocalized: spec.XAxisLabelLocalized,
            YAxisLabelLocalized: yAxis,
            UnitLabel: "kg",
            Points: points,
            ReferenceBands: []);

        string locale = LanguageMirroringService.NormalizeLocale(spec.LocaleTag);
        return new UiSurfaceSpecDto(
            Mode: UiSurfaceMode.DisplayAndTrack,
            PrimaryKind: UiPrimaryKind.TimeSeriesChart,
            TitleLocalized: spec.TitleLocalized,
            SubmitButtonLabelLocalized: LocalizeCloseLabel(locale),
            TimeSeriesChart: chart);
    }

    private static TimeSeriesChartPointItemDto MapTrainingPoint(
        TrainingProgressionPointDto point,
        bool suppressOneRepMaxCurve)
    {
        decimal plotted = !suppressOneRepMaxCurve && point.EstimatedOneRepMaxKg is decimal e1rm
            ? e1rm
            : point.TonnageKg;
        string flag = "normal";
        if (point.HasPainFlag)
        {
            flag = "pain_flagged";
        }
        else if (point.IsDeloadSession)
        {
            flag = "deload";
        }

        return new TimeSeriesChartPointItemDto(
            TimestampIso: point.PerformedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ValueDecimalText: plotted.ToString(CultureInfo.InvariantCulture),
            FlagCode: flag,
            SegmentIndex: 0);
    }

    private static List<TimeSeriesMarkerItemDto> BuildBiomarkerMarkers(ClinicalBiomarkerChartSpecDto spec)
    {
        List<TimeSeriesMarkerItemDto> markers = [];
        if (spec.MedicationMarkers is not null)
        {
            foreach (ClinicalChartMedicationMarkerDto med in spec.MedicationMarkers)
            {
                markers.Add(new TimeSeriesMarkerItemDto(
                    TimestampIso: med.EventAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    Label: med.Label,
                    Kind: med.IsStop ? "medication_stop" : "medication_start"));
            }
        }

        if (spec.RcvExcursionTimestamps is not null)
        {
            foreach (DateTimeOffset rcvTs in spec.RcvExcursionTimestamps)
            {
                markers.Add(new TimeSeriesMarkerItemDto(
                    TimestampIso: rcvTs.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    Label: "RCV",
                    Kind: "rcv_shift"));
            }
        }

        return markers;
    }

    private static string LocalizeCloseLabel(string locale) =>
        locale switch
        {
            LanguageMirroringService.RussianLocale => "Закрыть график",
            LanguageMirroringService.CzechLocale => "Zavřít graf",
            _ => "Close Chart",
        };
}
