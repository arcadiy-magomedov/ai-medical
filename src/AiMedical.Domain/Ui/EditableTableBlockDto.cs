using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// HITL extraction review table bound to <c>(patient_id, extraction_id, expected_revision)</c> (<c>SPEC-13</c> Sections 4.2 &amp; 5.4).
/// </summary>
/// <param name="BlockId">Deterministic block identifier.</param>
/// <param name="ExtractionId">Bound <c>extractions.extraction_id</c>.</param>
/// <param name="ExpectedRevision">Expected draft attempt/revision number.</param>
/// <param name="TitleLocalized">Localized table heading.</param>
/// <param name="Rows">Editable candidate rows.</param>
public sealed record EditableTableBlockDto(
    [property: JsonPropertyName("blockId")] string BlockId,
    [property: JsonPropertyName("extractionId")] Guid ExtractionId,
    [property: JsonPropertyName("expectedRevision")] int ExpectedRevision,
    [property: JsonPropertyName("titleLocalized")] string TitleLocalized,
    [property: JsonPropertyName("rows")] IReadOnlyList<EditableTableRowDto> Rows);
