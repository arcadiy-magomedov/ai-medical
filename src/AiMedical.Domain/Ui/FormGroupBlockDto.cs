using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Catalog-backed intake form block (<c>maxItems: 15</c> fields; zero freehand model prose).
/// </summary>
/// <param name="BlockId">Deterministic block identifier.</param>
/// <param name="TitleLocalized">Server-localized section heading.</param>
/// <param name="Fields">Ordered catalog-backed fields.</param>
public sealed record FormGroupBlockDto(
    [property: JsonPropertyName("blockId")] string BlockId,
    [property: JsonPropertyName("titleLocalized")] string TitleLocalized,
    [property: JsonPropertyName("fields")] IReadOnlyList<IntakeFieldSpecDto> Fields);
