using System.Globalization;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Units;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

internal static class LongitudinalTrendCalculatorCore
{
    public const string Citation =
        "KDIGO 2024 Clinical Practice Guideline for the Evaluation and Management of Chronic Kidney Disease (Rapid GFR Decline > 5 mL/min/1.73m2/yr); Fearon K et al., Lancet Oncol. 2011;12(5):489-495 & NICE CG32 (>= 5% Unintentional Weight Loss in <= 6 Months).";

    public static CalculationOutcome<LongitudinalTrendResult> Compute(
        IReadOnlyList<LongitudinalPointInput> observations,
        LongitudinalTrendKind trendKind,
        string provenanceId)
    {
        if (observations.Count < 2)
        {
            return CalculationOutcome.Failure<LongitudinalTrendResult>(
                "INSUFFICIENT_OBSERVATION_POINTS",
                "At least 2 chronological observations are required to compute a longitudinal trend.",
                provenanceId,
                Citation);
        }

        if (!ValidateSeriesHomogeneity(observations, out string? errorCode, out string? errorMessage))
        {
            return CalculationOutcome.Failure<LongitudinalTrendResult>(
                errorCode ?? "INHOMOGENEOUS_LONGITUDINAL_SERIES",
                errorMessage ?? "Observations in a longitudinal series must share the same analyte and specimen matrix.",
                provenanceId,
                Citation);
        }

        List<LongitudinalPointInput> ordered = [.. observations.OrderBy(static point => point.TimestampUtc)];
        if (!TryNormalizeValues(ordered, out List<decimal> normalizedValues, out string canonicalUnit, out string? unitError))
        {
            return CalculationOutcome.Failure<LongitudinalTrendResult>(
                "INCOMPATIBLE_SERIES_UNITS",
                unitError ?? "Failed to normalize longitudinal series units.",
                provenanceId,
                Citation);
        }

        return BuildTrendOutcome(ordered, normalizedValues, canonicalUnit, trendKind, provenanceId);
    }

    private static CalculationOutcome<LongitudinalTrendResult> BuildTrendOutcome(
        List<LongitudinalPointInput> ordered,
        List<decimal> values,
        string canonicalUnit,
        LongitudinalTrendKind trendKind,
        string provenanceId)
    {
        decimal baseline = values[0];
        decimal previous = values[^2];
        decimal latest = values[^1];
        decimal deltaPrev = DecimalMath.Round(latest - previous, 4);
        decimal deltaBase = DecimalMath.Round(latest - baseline, 4);
        decimal? pctPrev = previous != 0m ? DecimalMath.Round(((latest - previous) / decimal.Abs(previous)) * 100m, 2) : null;
        decimal? pctBase = baseline != 0m ? DecimalMath.Round(((latest - baseline) / decimal.Abs(baseline)) * 100m, 2) : null;

        DateTimeOffset t0 = ordered[0].TimestampUtc;
        decimal totalDays = (decimal)(ordered[^1].TimestampUtc - t0).Ticks / TimeSpan.TicksPerDay;
        var codes = new List<string>();

        (decimal? dailySlope, decimal? monthlySlope, decimal? annualSlope) = ComputeOlsSlopes(ordered, values, totalDays, codes);
        bool significant = EvaluateClinicalSignificance(trendKind, totalDays, deltaBase, pctBase, annualSlope, codes);

        return CalculationOutcome.Success(
            new LongitudinalTrendResult(
                PointCount: ordered.Count,
                BaselineValue: DecimalMath.Round(baseline, 4),
                PreviousValue: DecimalMath.Round(previous, 4),
                LatestValue: DecimalMath.Round(latest, 4),
                CanonicalUnit: canonicalUnit,
                AbsoluteDeltaFromPrevious: deltaPrev,
                AbsoluteDeltaFromBaseline: deltaBase,
                PercentChangeFromPrevious: pctPrev,
                PercentChangeFromBaseline: pctBase,
                DailyOlsSlope: dailySlope,
                MonthlyOlsSlope30Day: monthlySlope,
                AnnualizedOlsSlope: annualSlope,
                ElapsedDaysTotal: DecimalMath.Round(totalDays, 3),
                IsClinicallySignificant: significant,
                SignificanceAndGuardCodes: codes),
            provenanceId,
            Citation);
    }

    private static (decimal? Daily, decimal? Monthly, decimal? Annual) ComputeOlsSlopes(
        List<LongitudinalPointInput> ordered,
        List<decimal> values,
        decimal totalDays,
        List<string> codes)
    {
        if (totalDays < 1.0m)
        {
            codes.Add("INSUFFICIENT_TIME_SPAN_UNDER_24H");
            return (null, null, null);
        }

        if (totalDays < 14.0m)
        {
            codes.Add("SHORT_TIME_SPAN_UNDER_14D_CAUTION");
        }

        int count = ordered.Count;
        DateTimeOffset t0 = ordered[0].TimestampUtc;
        Span<decimal> xDays = count <= 64 ? stackalloc decimal[count] : new decimal[count];
        decimal sumX = 0m;
        decimal sumY = 0m;

        for (int index = 0; index < count; index++)
        {
            decimal x = (decimal)(ordered[index].TimestampUtc - t0).Ticks / TimeSpan.TicksPerDay;
            xDays[index] = x;
            sumX += x;
            sumY += values[index];
        }

        decimal meanX = sumX / count;
        decimal meanY = sumY / count;
        decimal numerator = 0m;
        decimal denominator = 0m;

        for (int index = 0; index < count; index++)
        {
            decimal dx = xDays[index] - meanX;
            numerator += dx * (values[index] - meanY);
            denominator += dx * dx;
        }

        if (denominator <= 0m)
        {
            codes.Add("DEGENERATE_ZERO_VARIANCE_TIMESTAMPS");
            return (null, null, null);
        }

        decimal daily = numerator / denominator;
        return (
            DecimalMath.Round(daily, 6),
            DecimalMath.Round(daily * 30m, 4),
            DecimalMath.Round(daily * 365.25m, 4));
    }

    private static bool EvaluateClinicalSignificance(
        LongitudinalTrendKind trendKind,
        decimal totalDays,
        decimal deltaBaseline,
        decimal? pctBaseline,
        decimal? annualSlope,
        List<string> codes)
    {
        bool significant = false;
        if (trendKind == LongitudinalTrendKind.BodyWeight && pctBaseline.HasValue)
        {
            if (totalDays <= 183m && pctBaseline.Value <= -5.0m)
            {
                codes.Add("SIGNIFICANT_WEIGHT_LOSS_GE_5PCT_IN_6M");
                significant = true;
            }
            else if (totalDays <= 366m && pctBaseline.Value <= -10.0m)
            {
                codes.Add("SIGNIFICANT_WEIGHT_LOSS_GE_10PCT_IN_12M");
                significant = true;
            }
        }

        if (trendKind == LongitudinalTrendKind.Egfr && annualSlope is < -5.0m)
        {
            codes.Add("KDIGO_RAPID_EGFR_DECLINE_GT_5_ML_MIN_YR");
            significant = true;
        }

        if (trendKind == LongitudinalTrendKind.HbA1c && decimal.Abs(deltaBaseline) >= 5.0m)
        {
            codes.Add("CLINICALLY_MEANINGFUL_HBA1C_SHIFT");
            significant = true;
        }

        return significant;
    }

    private static bool ValidateSeriesHomogeneity(
        IReadOnlyList<LongitudinalPointInput> observations,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;
        string? expectedLoinc = observations[0].LoincCode?.Value;
        SpecimenMatrix? expectedMatrix = observations[0].SpecimenMatrix;

        foreach (LongitudinalPointInput point in observations)
        {
            if (!string.Equals(point.ValueComparator, "=", StringComparison.Ordinal) && !string.IsNullOrEmpty(point.ValueComparator))
            {
                errorCode = "CENSORED_INEQUALITY_INPUT";
                errorMessage = string.Create(CultureInfo.InvariantCulture, $"Cannot compute exact numeric slope across censored inequality observation '{point.ValueComparator} {point.Value}'.");
                return false;
            }

            if (expectedLoinc is not null && point.LoincCode is not null && !string.Equals(expectedLoinc, point.LoincCode.Value, StringComparison.Ordinal))
            {
                errorCode = "HETEROGENEOUS_LOINC_CODES";
                errorMessage = "All points in a longitudinal biomarker series must share the same LOINC code.";
                return false;
            }

            if (expectedMatrix.HasValue && point.SpecimenMatrix.HasValue && expectedMatrix.Value != point.SpecimenMatrix.Value)
            {
                errorCode = "HETEROGENEOUS_SPECIMEN_MATRIX";
                errorMessage = "Cannot combine distinct specimen matrices (for example, serum vs urine) in one trend.";
                return false;
            }
        }

        return true;
    }

    private static bool TryNormalizeValues(
        List<LongitudinalPointInput> ordered,
        out List<decimal> normalizedValues,
        out string canonicalUnit,
        out string? errorMessage)
    {
        normalizedValues = new List<decimal>(ordered.Count);
        errorMessage = null;

        LoincCode? loinc = ordered[0].LoincCode;
        string firstUnit = string.IsNullOrWhiteSpace(ordered[0].Unit) ? "unit" : UcumUnitConverter.NormalizeUnitToken(ordered[0].Unit);
        canonicalUnit = firstUnit;

        if (loinc is not null)
        {
            CalculationOutcome<CanonicalUnitValue> firstCanonical = UcumUnitConverter.ConvertToCanonical(loinc, ordered[0].Value, firstUnit);
            if (firstCanonical.IsSuccess && firstCanonical.Value is not null)
            {
                canonicalUnit = firstCanonical.Value.CanonicalUnit.Value;
            }
        }

        foreach (LongitudinalPointInput point in ordered)
        {
            string unit = string.IsNullOrWhiteSpace(point.Unit) ? canonicalUnit : UcumUnitConverter.NormalizeUnitToken(point.Unit);
            if (string.Equals(unit, canonicalUnit, StringComparison.Ordinal))
            {
                normalizedValues.Add(point.Value);
                continue;
            }

            if (loinc is null)
            {
                errorMessage = string.Create(CultureInfo.InvariantCulture, $"Cross-unit normalization ('{unit}' -> '{canonicalUnit}') requires a LOINC code.");
                return false;
            }

            CalculationOutcome<decimal> converted = UcumUnitConverter.Convert(loinc, point.Value, unit, canonicalUnit);
            if (!converted.IsSuccess)
            {
                errorMessage = converted.ErrorMessage;
                return false;
            }

            normalizedValues.Add(converted.Value);
        }

        return true;
    }
}
