using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Represents a deterministic multilingual catalog match mapping a Czech (<c>cs</c>), Russian (<c>ru</c>), or English (<c>en</c>) analyte label to canonical LOINC and UCUM metadata.
/// </summary>
/// <param name="LoincCode">Canonical <see cref="Primitives.LoincCode"/>.</param>
/// <param name="CanonicalNameEn">Canonical English analyte display name.</param>
/// <param name="SpecimenMatrix">Canonical biological specimen matrix.</param>
/// <param name="CanonicalUcumUnit">Preferred canonical <see cref="UcumUnit"/>.</param>
/// <param name="MolecularWeightGramsPerMole">Optional molar mass (<c>g/mol</c>) for deterministic <c>mmol/L &lt;-&gt; mg/dL</c> conversions.</param>
/// <param name="MatchedSynonym">Catalog synonym entry that matched the query.</param>
/// <param name="MatchedLanguageTag">BCP-47 language tag of <paramref name="MatchedSynonym"/> (<c>cs</c>, <c>ru</c>, or <c>en</c>).</param>
/// <param name="MappingStatus">Confidence level of the LOINC mapping.</param>
public sealed record AnalyteCatalogMatch(
    LoincCode LoincCode,
    string CanonicalNameEn,
    SpecimenMatrix SpecimenMatrix,
    UcumUnit CanonicalUcumUnit,
    decimal? MolecularWeightGramsPerMole,
    string MatchedSynonym,
    string MatchedLanguageTag,
    LoincMappingStatus MappingStatus);
