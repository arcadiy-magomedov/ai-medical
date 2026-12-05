using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Interactive anterior/posterior anatomical zone selector (<c>SPEC-13</c> Section 4.1).
/// </summary>
/// <param name="BlockId">Deterministic block identifier.</param>
/// <param name="TitleLocalized">Server-localized section heading.</param>
/// <param name="Silhouette">Server-derived <see cref="BodySilhouetteKind"/> (<c>adult</c> vs <c>pediatric</c>).</param>
/// <param name="AllowedZones">Closed list of selectable anatomical zone codes.</param>
/// <param name="MaxSelections">Maximum selectable zones (<c>1..27</c>).</param>
public sealed record BodyMapSelectorBlockDto(
    [property: JsonPropertyName("blockId")] string BlockId,
    [property: JsonPropertyName("titleLocalized")] string TitleLocalized,
    [property: JsonPropertyName("silhouette")] BodySilhouetteKind Silhouette,
    [property: JsonPropertyName("allowedZones")] IReadOnlyList<string> AllowedZones,
    [property: JsonPropertyName("maxSelections")] int MaxSelections = 12);
