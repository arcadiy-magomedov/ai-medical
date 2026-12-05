namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Combined result of NIH ODS / EFSA micronutrient <c>UL</c> safety checks and lab–nutrition clinical locks (<c>SPEC-14</c>).
/// </summary>
/// <param name="EvaluatedItems">Per-nutrient <c>UL</c> evaluation rows.</param>
/// <param name="HasAnyUpperLimitBreach">True when any nutrient exceeds either EFSA or NIH ODS <c>UL</c>.</param>
/// <param name="FerritinMaskedByAcutePhaseCrp">True when elevated <c>CRP (&gt; 5 mg/L)</c> may mask true/functional iron deficiency despite apparently normal ferritin (<c>&lt; 100 ug/L</c>).</param>
/// <param name="CeliacPreTestGlutenLockActive">True when gluten elimination must be deferred until <c>tTG-IgA + total serum IgA</c> testing completes.</param>
/// <param name="LowFodmapReintroductionRequired">True when time-limited (<c>2–6 weeks</c>) low-FODMAP restriction requires structured subgroup reintroduction.</param>
/// <param name="ClinicalRuleCodes">Machine-readable clinical nutrition rule codes triggered.</param>
public sealed record MicronutrientSafetyResult(
    IReadOnlyList<MicronutrientUlEvaluationItem> EvaluatedItems,
    bool HasAnyUpperLimitBreach,
    bool FerritinMaskedByAcutePhaseCrp,
    bool CeliacPreTestGlutenLockActive,
    bool LowFodmapReintroductionRequired,
    IReadOnlyList<string> ClinicalRuleCodes);
