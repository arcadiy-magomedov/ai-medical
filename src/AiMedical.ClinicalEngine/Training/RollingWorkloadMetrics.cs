using AiMedical.Domain.Training;

namespace AiMedical.ClinicalEngine.Training;

/// <summary>
/// Rolling 7-day acute vs 28-day chronic workload ratio (<c>ACWR</c>) and week-over-week volume-spike metrics in <see cref="decimal"/> precision.
/// </summary>
/// <param name="Acute7dTonnageKg">Rolling 7-day external tonnage in kilograms (<see cref="decimal"/>).</param>
/// <param name="Chronic28dWeeklyAvgTonnageKg">Rolling 28-day chronic weekly average external tonnage in kilograms (<see cref="decimal"/>).</param>
/// <param name="CoupledAcwr">Coupled 7d:28d <c>ACWR</c> (<see cref="decimal"/>), or <see langword="null"/> when cold-start guard applies.</param>
/// <param name="UncoupledAcwr">Uncoupled 7d:21d <c>ACWR</c> (<see cref="decimal"/>), or <see langword="null"/> when cold-start guard applies.</param>
/// <param name="WeekOverWeekDeltaPct">Week-over-week percentage change in external tonnage (<c>(W0 - W1) / W1 * 100m</c>).</param>
/// <param name="RiskZone">Classified <see cref="AcwrRiskZone"/>.</param>
/// <param name="WeeklyVolumeSpikeOver15Pct">True when week-over-week volume growth strictly exceeds <c>+15.0m%</c>.</param>
/// <param name="IsPostDeloadRebound">True when <c>&gt; 15%</c> growth reflects returning from a prior deload week rather than an unconditioned spike.</param>
/// <param name="GuardCodes">Deterministic workload guard and alert codes.</param>
/// <param name="CalculationProvenanceId">Deterministic SHA-256 calculation provenance identifier.</param>
public sealed record RollingWorkloadMetrics(
    decimal Acute7dTonnageKg,
    decimal Chronic28dWeeklyAvgTonnageKg,
    decimal? CoupledAcwr,
    decimal? UncoupledAcwr,
    decimal? WeekOverWeekDeltaPct,
    AcwrRiskZone RiskZone,
    bool WeeklyVolumeSpikeOver15Pct,
    bool IsPostDeloadRebound,
    IReadOnlyList<string> GuardCodes,
    string CalculationProvenanceId);
