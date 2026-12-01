namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic Fibrosis-4 (<c>FIB-4</c>) index result for adult (<c>&gt;= 18y</c>) non-invasive hepatic fibrosis risk stratification.
/// </summary>
/// <param name="Fib4Score">Computed FIB-4 score (<see cref="decimal"/>).</param>
/// <param name="RiskStageCode">Age-adjusted fibrosis risk category (<c>LOW_FIBROSIS_RISK</c>, <c>INDETERMINATE_FIBROSIS_RISK</c>, or <c>HIGH_ADVANCED_FIBROSIS_RISK</c>).</param>
/// <param name="ClinicalCaveatCodes">Deterministic caveat flags (for example, reduced diagnostic specificity/sensitivity under age 35).</param>
public sealed record Fib4Result(
    decimal Fib4Score,
    string RiskStageCode,
    IReadOnlyList<string> ClinicalCaveatCodes);
