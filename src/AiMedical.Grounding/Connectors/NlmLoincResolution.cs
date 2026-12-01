using AiMedical.Domain.Primitives;

namespace AiMedical.Grounding.Connectors;

/// <summary>
/// Represents a single LOINC laboratory test item resolved from the NLM Clinical Tables API.
/// </summary>
/// <param name="LoincCode">Validated canonical <see cref="AiMedical.Domain.Primitives.LoincCode"/>.</param>
/// <param name="LongCommonName">Canonical English LOINC long common name.</param>
/// <param name="Component">Optional analyte component name.</param>
/// <param name="SystemSpecimen">Optional LOINC specimen system code (for example, <c>Ser/Plas</c> or <c>Bld</c>).</param>
/// <param name="Property">Optional LOINC measurement property (for example, <c>MCnc</c>, <c>SCnc</c>, or <c>CCnc</c>).</param>
/// <param name="ExampleUcumUnit">Optional validated <see cref="UcumUnit"/> example.</param>
public sealed record NlmLoincResolution(
    LoincCode LoincCode,
    string LongCommonName,
    string? Component,
    string? SystemSpecimen,
    string? Property,
    UcumUnit? ExampleUcumUnit);
