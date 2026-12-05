using System.Text.Json.Serialization;
using AiMedical.Domain.Ui;

namespace AiMedical.Bot.Host.MiniApp.Reducers;

/// <summary>
/// Client interaction delta for <c>table_confirmed</c> (<c>SPEC-13</c> Section 5.4, <c>F14</c>).
/// </summary>
internal sealed record TableConfirmEventDeltaDto(
    [property: JsonPropertyName("expectedRevision")] int ExpectedRevision,
    [property: JsonPropertyName("rows")] IReadOnlyList<EditableTableRowDto> Rows);
