namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Finite-sample <c>Theil-Sen</c> median pairwise slope ($n \ge 4$, span $\ge 30$ days) and trajectory shape summary (<c>SPEC-10</c> M5).
/// </summary>
/// <param name="Shape">Trajectory shape classification.</param>
/// <param name="ElectedDailyPointCount">Number of distinct uncensored collection days.</param>
/// <param name="SpanDays">Calendar days between first and latest uncensored daily points.</param>
/// <param name="SlopePer30Days">Median pairwise slope in canonical units per 30 days ($n \ge 4$, span $\ge 30$ days).</param>
/// <param name="SlopeP25Per30Days">25th percentile pairwise slope per 30 days.</param>
/// <param name="SlopeP75Per30Days">75th percentile pairwise slope per 30 days.</param>
/// <param name="PercentPerYear">Annualized percentage velocity normalized by positive baseline/setpoint.</param>
/// <param name="EndpointInfluential">True if dropping the first or last point flips slope sign or halves magnitude.</param>
/// <param name="RangesDiffer">True if normalized lab-printed reference bounds differ across points in this series.</param>
public sealed record TheilSenTrendResult(
    TrajectoryShapeKind Shape,
    int ElectedDailyPointCount,
    int SpanDays,
    decimal? SlopePer30Days,
    decimal? SlopeP25Per30Days,
    decimal? SlopeP75Per30Days,
    decimal? PercentPerYear,
    bool EndpointInfluential,
    bool RangesDiffer);
