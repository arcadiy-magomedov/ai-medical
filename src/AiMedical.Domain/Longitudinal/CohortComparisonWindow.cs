namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Summary statistics for a single calendar window in <c>compute_series_comparison</c> (<c>SPEC-11</c> Section 2.3).
/// </summary>
/// <param name="StartDate">Inclusive window start date.</param>
/// <param name="EndDate">Inclusive window end date.</param>
/// <param name="PointCount">Uncensored point count inside the window.</param>
/// <param name="Median">Median canonical value.</param>
/// <param name="Mean">Arithmetic mean canonical value.</param>
/// <param name="Min">Minimum canonical value.</param>
/// <param name="Max">Maximum canonical value.</param>
/// <param name="IqrLow">25th percentile value.</param>
/// <param name="IqrHigh">75th percentile value.</param>
public sealed record CohortComparisonWindow(
    DateOnly StartDate,
    DateOnly EndDate,
    int PointCount,
    decimal? Median,
    decimal? Mean,
    decimal? Min,
    decimal? Max,
    decimal? IqrLow,
    decimal? IqrHigh);
