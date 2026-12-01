using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Represents a timestamped quantitative observation point supplied to <see cref="ClinicalCalculators.ComputeLongitudinalTrend"/>.
/// </summary>
/// <param name="TimestampUtc">UTC specimen collection or anthropometric measurement timestamp.</param>
/// <param name="Value">Numeric value (<see cref="decimal"/>).</param>
/// <param name="Unit">Unit string associated with <paramref name="Value"/>.</param>
/// <param name="ValueComparator">Relational comparator (<c>=</c> for exact uncensored observations).</param>
/// <param name="LoincCode">Optional <see cref="AiMedical.Domain.Primitives.LoincCode"/> used for homogeneity verification and cross-unit canonicalization.</param>
/// <param name="SpecimenMatrix">Optional <see cref="AiMedical.Domain.Clinical.SpecimenMatrix"/> used to block invalid cross-matrix comparisons.</param>
public sealed record LongitudinalPointInput(
    DateTimeOffset TimestampUtc,
    decimal Value,
    string Unit,
    string ValueComparator = "=",
    LoincCode? LoincCode = null,
    SpecimenMatrix? SpecimenMatrix = null);
