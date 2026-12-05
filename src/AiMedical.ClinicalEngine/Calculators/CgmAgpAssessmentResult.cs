namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic International Consensus / ADA 2026 CGM Ambulatory Glucose Profile (AGP) evaluation (<c>SPEC-14</c>).
/// </summary>
/// <param name="MeanGlucoseMgDl">Normalized mean sensor glucose in <c>mg/dL</c>.</param>
/// <param name="MeanGlucoseMmolL">Normalized mean sensor glucose in <c>mmol/L</c>.</param>
/// <param name="GlucoseManagementIndicatorPercent">Bergenstal 2018 <c>GMI %</c> (<c>3.31 + 0.02392 * meanGlucoseMgDl</c>).</param>
/// <param name="MeetsTimeInRangeTarget">True when <c>TIR 70..180 &gt; 70%</c>.</param>
/// <param name="MeetsHypoglycemiaUnder70Target">True when <c>TBR &lt; 70 &lt; 4%</c>.</param>
/// <param name="MeetsHypoglycemiaUnder54Target">True when <c>TBR &lt; 54 &lt; 1%</c>.</param>
/// <param name="MeetsGlycemicVariabilityTarget">True when <c>CV &lt;= 36%</c>.</param>
/// <param name="ActionFlags">Prioritized clinical action codes (always prioritizing hypoglycemia reduction first).</param>
public sealed record CgmAgpAssessmentResult(
    decimal MeanGlucoseMgDl,
    decimal MeanGlucoseMmolL,
    decimal GlucoseManagementIndicatorPercent,
    bool MeetsTimeInRangeTarget,
    bool MeetsHypoglycemiaUnder70Target,
    bool MeetsHypoglycemiaUnder54Target,
    bool MeetsGlycemicVariabilityTarget,
    IReadOnlyList<string> ActionFlags);
