namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Input metrics for Continuous Glucose Monitoring (CGM) Ambulatory Glucose Profile (AGP) evaluation (<c>SPEC-14</c>).
/// </summary>
/// <param name="MeanGlucose">Mean sensor glucose across the wear period.</param>
/// <param name="MeanGlucoseUnit">Unit of <paramref name="MeanGlucose"/> (<c>mg/dL</c> or <c>mmol/L</c>).</param>
/// <param name="TimeInRange70To180Percent">Percentage of sensor readings within <c>70..180 mg/dL</c> (<c>3.9..10.0 mmol/L</c>).</param>
/// <param name="TimeBelowRangeUnder70Percent">Percentage of sensor readings <c>&lt; 70 mg/dL</c> (<c>&lt; 3.9 mmol/L</c>), inclusive of <c>&lt; 54 mg/dL</c>.</param>
/// <param name="TimeBelowRangeUnder54Percent">Percentage of sensor readings <c>&lt; 54 mg/dL</c> (<c>&lt; 3.0 mmol/L</c>; Level 2 hypoglycemia).</param>
/// <param name="CoefficientOfVariationPercent">Glycemic variability <c>%CV</c> (<c>SD / Mean * 100</c>).</param>
/// <param name="TimeAboveRangeOver180Percent">Optional percentage of readings <c>&gt; 180 mg/dL</c> (<c>&gt; 10.0 mmol/L</c>).</param>
/// <param name="TimeAboveRangeOver250Percent">Optional percentage of readings <c>&gt; 250 mg/dL</c> (<c>&gt; 13.9 mmol/L</c>).</param>
public sealed record CgmAgpInput(
    decimal MeanGlucose,
    string MeanGlucoseUnit,
    decimal TimeInRange70To180Percent,
    decimal TimeBelowRangeUnder70Percent,
    decimal TimeBelowRangeUnder54Percent,
    decimal CoefficientOfVariationPercent,
    decimal? TimeAboveRangeOver180Percent = null,
    decimal? TimeAboveRangeOver250Percent = null);
