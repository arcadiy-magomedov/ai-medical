using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Represents a deterministic multilingual catalog match mapping a Czech (<c>cs</c>), Russian (<c>ru</c>), or English (<c>en</c>) medication or supplement name to RxNorm/UNII/ATC and interference tags.
/// </summary>
/// <param name="RxCui">Canonical <see cref="Primitives.RxCui"/> when mapped in RxNorm.</param>
/// <param name="UniiOrAtcCode">Fallback FDA UNII or WHO ATC code for supplements or European formulations.</param>
/// <param name="CanonicalNameEn">Canonical English ingredient/substance name.</param>
/// <param name="DefaultCategory">Default <see cref="MedicationItemCategory"/>.</param>
/// <param name="DefaultWashoutWindowHours">Recommended post-stop washout window in hours (<see cref="decimal"/>).</param>
/// <param name="LabInterferenceTags">Known pre-analytical lab or exercise safety tags (for example, <c>biotin_immunoassay</c>).</param>
/// <param name="MatchedSynonym">Catalog synonym entry that matched the query.</param>
/// <param name="MatchedLanguageTag">BCP-47 language tag of <paramref name="MatchedSynonym"/> (<c>cs</c>, <c>ru</c>, or <c>en</c>).</param>
public sealed record MedicationCatalogMatch(
    RxCui? RxCui,
    string? UniiOrAtcCode,
    string CanonicalNameEn,
    MedicationItemCategory DefaultCategory,
    decimal DefaultWashoutWindowHours,
    IReadOnlyList<string> LabInterferenceTags,
    string MatchedSynonym,
    string MatchedLanguageTag);
