using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.ReferenceRanges;

/// <summary>
/// Represents the deterministic outcome of evaluating a laboratory result against critical panic alert thresholds.
/// </summary>
/// <param name="IsCriticalPanic">True when the result crosses a critical low (<c>LL</c>) or critical high (<c>HH</c>) alert threshold.</param>
/// <param name="Classification">Critical abnormality classification (<see cref="LabAbnormalityClassification.CriticalPanicLow"/> or <see cref="LabAbnormalityClassification.CriticalPanicHigh"/>) when triggered; otherwise, <see langword="null"/>.</param>
/// <param name="PanicCode">Machine-readable critical panic code when triggered.</param>
/// <param name="CanonicalValue">Measurement converted to the analyte's canonical <see cref="UcumUnit"/> (<see cref="decimal"/>).</param>
/// <param name="CanonicalUnit">Canonical <see cref="UcumUnit"/> in which thresholds were evaluated.</param>
/// <param name="CriticalLowBelow">Exclusive lower critical panic cutoff (<c>value &lt; CriticalLowBelow</c>), when defined.</param>
/// <param name="CriticalHighAtOrAbove">Inclusive upper critical panic cutoff (<c>value &gt;= CriticalHighAtOrAbove</c>), when defined.</param>
/// <param name="UrgentEscalationNote">Clinical urgent-review advisory when <paramref name="IsCriticalPanic"/> is <see langword="true"/>.</param>
public sealed record PanicThresholdEvaluation(
    bool IsCriticalPanic,
    LabAbnormalityClassification? Classification,
    string? PanicCode,
    decimal CanonicalValue,
    UcumUnit CanonicalUnit,
    decimal? CriticalLowBelow,
    decimal? CriticalHighAtOrAbove,
    string? UrgentEscalationNote);
