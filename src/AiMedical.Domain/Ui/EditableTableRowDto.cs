using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Editable row inside <see cref="EditableTableBlockDto"/> for HITL laboratory/document extraction review.
/// </summary>
/// <param name="RowIndex">0-based row index.</param>
/// <param name="Included">Whether this row should be committed on confirmation.</param>
/// <param name="NameText">Extracted analyte/item label.</param>
/// <param name="ValueText">Extracted value text.</param>
/// <param name="UnitText">Extracted unit text.</param>
/// <param name="RefRangeText">Extracted reference interval text.</param>
/// <param name="PrintedFlagText">Extracted printed abnormality flag.</param>
/// <param name="LocalDateIso">Optional row observation date (<c>YYYY-MM-DD</c>).</param>
public sealed record EditableTableRowDto(
    [property: JsonPropertyName("rowIndex")] int RowIndex,
    [property: JsonPropertyName("included")] bool Included,
    [property: JsonPropertyName("nameText")] string NameText,
    [property: JsonPropertyName("valueText")] string ValueText,
    [property: JsonPropertyName("unitText")] string UnitText,
    [property: JsonPropertyName("refRangeText")] string RefRangeText,
    [property: JsonPropertyName("printedFlagText")] string PrintedFlagText,
    [property: JsonPropertyName("localDateIso")] string? LocalDateIso = null);
