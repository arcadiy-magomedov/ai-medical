namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Deterministic evaluation of a single micronutrient intake against age-stratified NIH ODS and EFSA Tolerable Upper Intake Levels (<c>UL</c>).
/// </summary>
/// <param name="CanonicalNutrientCode">Normalized nutrient code.</param>
/// <param name="NormalizedDailyAmount">Daily intake normalized to canonical <paramref name="CanonicalUnit"/>.</param>
/// <param name="CanonicalUnit">Canonical evaluation unit (<c>mg</c> or <c>ug</c>).</param>
/// <param name="NihOdsUpperLimit">Age-stratified US FNB / NIH ODS <c>UL</c> in <paramref name="CanonicalUnit"/>.</param>
/// <param name="EfsaUpperLimit">Age-stratified European EFSA <c>UL</c> in <paramref name="CanonicalUnit"/>.</param>
/// <param name="ExceedsEfsaUpperLimit">True when <paramref name="NormalizedDailyAmount"/> exceeds <paramref name="EfsaUpperLimit"/>.</param>
/// <param name="ExceedsNihOdsUpperLimit">True when <paramref name="NormalizedDailyAmount"/> exceeds <paramref name="NihOdsUpperLimit"/>.</param>
/// <param name="ToxicityAndClinicalWarning">Specific clinical toxicity mechanism (for example, Vitamin B6 sensory neuropathy or Zinc-induced copper depletion).</param>
public sealed record MicronutrientUlEvaluationItem(
    string CanonicalNutrientCode,
    decimal NormalizedDailyAmount,
    string CanonicalUnit,
    decimal NihOdsUpperLimit,
    decimal EfsaUpperLimit,
    bool ExceedsEfsaUpperLimit,
    bool ExceedsNihOdsUpperLimit,
    string? ToxicityAndClinicalWarning);
