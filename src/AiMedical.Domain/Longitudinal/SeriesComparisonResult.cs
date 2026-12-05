namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Deterministic window-to-window series comparison output for <c>compute_series_comparison</c> (<c>SPEC-11</c> Section 2.3).
/// </summary>
/// <param name="SeriesId">Canonical series identifier.</param>
/// <param name="CanonicalUnitUcum">Canonical UCUM unit.</param>
/// <param name="BaselineWindow">Earlier or reference window summary.</param>
/// <param name="FollowupWindow">Later or comparison window summary.</param>
/// <param name="MedianDelta">Signed difference (<c>Followup.Median - Baseline.Median</c>).</param>
/// <param name="RelativeMedianShiftFraction">Signed relative shift (<c>MedianDelta / Baseline.Median</c>).</param>
/// <param name="RcvEvaluation">Qualified RCV classification between baseline and follow-up medians.</param>
/// <param name="MethodChangedAcrossWindows">Whether assay method keys differ between the two windows.</param>
/// <param name="RangesDiffer">Whether normalized reference bounds differ across points.</param>
public sealed record SeriesComparisonResult(
    string SeriesId,
    string CanonicalUnitUcum,
    CohortComparisonWindow BaselineWindow,
    CohortComparisonWindow FollowupWindow,
    decimal? MedianDelta,
    decimal? RelativeMedianShiftFraction,
    RcvEvaluationResult RcvEvaluation,
    bool MethodChangedAcrossWindows,
    bool RangesDiffer);
