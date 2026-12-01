using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Units;

/// <summary>
/// Represents a canonicalized laboratory measurement paired with its canonical <see cref="UcumUnit"/>.
/// </summary>
/// <param name="Value">Converted numeric value in <see cref="decimal"/> precision.</param>
/// <param name="CanonicalUnit">Case-sensitive canonical <see cref="UcumUnit"/>.</param>
public sealed record CanonicalUnitValue(
    decimal Value,
    UcumUnit CanonicalUnit);
