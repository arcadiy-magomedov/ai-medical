namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic Ordinary Least Squares (<c>OLS</c>) longitudinal slope, delta, percent-change, and clinical-significance result in <see cref="decimal"/> precision.
/// </summary>
/// <param name="PointCount">Number of chronologically ordered points analyzed (<c>&gt;= 2</c>).</param>
/// <param name="BaselineValue">Earliest observation value in <paramref name="CanonicalUnit"/>.</param>
/// <param name="PreviousValue">Second-most-recent observation value in <paramref name="CanonicalUnit"/>.</param>
/// <param name="LatestValue">Most recent observation value in <paramref name="CanonicalUnit"/>.</param>
/// <param name="CanonicalUnit">Resolved canonical unit across all points.</param>
/// <param name="AbsoluteDeltaFromPrevious">Signed change <c>LatestValue - PreviousValue</c>.</param>
/// <param name="AbsoluteDeltaFromBaseline">Signed change <c>LatestValue - BaselineValue</c>.</param>
/// <param name="PercentChangeFromPrevious">Percentage change vs previous point (<see langword="null"/> if <c>PreviousValue == 0m</c>).</param>
/// <param name="PercentChangeFromBaseline">Percentage change vs baseline point (<see langword="null"/> if <c>BaselineValue == 0m</c>).</param>
/// <param name="DailyOlsSlope">Ordinary Least Squares linear slope per 24-hour day (<see langword="null"/> when elapsed span is under 24 hours).</param>
/// <param name="MonthlyOlsSlope30Day">Ordinary Least Squares linear slope per 30-day month (<c>DailyOlsSlope * 30m</c>).</param>
/// <param name="AnnualizedOlsSlope">Ordinary Least Squares linear slope per Julian year (<c>DailyOlsSlope * 365.25m</c>).</param>
/// <param name="ElapsedDaysTotal">Total elapsed time in days from baseline to latest observation (<see cref="decimal"/>).</param>
/// <param name="IsClinicallySignificant">True when a domain clinical-significance threshold (for example, <c>&gt;= 5%</c> weight loss within 6 months or KDIGO rapid eGFR decline) is met.</param>
/// <param name="SignificanceAndGuardCodes">Machine-readable clinical-significance and time-span guard codes.</param>
public sealed record LongitudinalTrendResult(
    int PointCount,
    decimal BaselineValue,
    decimal PreviousValue,
    decimal LatestValue,
    string CanonicalUnit,
    decimal AbsoluteDeltaFromPrevious,
    decimal AbsoluteDeltaFromBaseline,
    decimal? PercentChangeFromPrevious,
    decimal? PercentChangeFromBaseline,
    decimal? DailyOlsSlope,
    decimal? MonthlyOlsSlope30Day,
    decimal? AnnualizedOlsSlope,
    decimal ElapsedDaysTotal,
    bool IsClinicallySignificant,
    IReadOnlyList<string> SignificanceAndGuardCodes);
