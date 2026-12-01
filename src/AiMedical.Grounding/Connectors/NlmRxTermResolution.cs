using AiMedical.Domain.Primitives;

namespace AiMedical.Grounding.Connectors;

/// <summary>
/// Represents a single medication or supplement concept resolved from NLM Clinical Tables RxTerms or RxNav.
/// </summary>
/// <param name="RxCui">Validated canonical <see cref="AiMedical.Domain.Primitives.RxCui"/>.</param>
/// <param name="DisplayName">Canonical English display name.</param>
/// <param name="DoseForm">Optional RxTerms dose form description.</param>
/// <param name="StrengthsAndForms">Available strength and dosage form descriptors.</param>
public sealed record NlmRxTermResolution(
    RxCui RxCui,
    string DisplayName,
    string? DoseForm,
    IReadOnlyList<string> StrengthsAndForms);
