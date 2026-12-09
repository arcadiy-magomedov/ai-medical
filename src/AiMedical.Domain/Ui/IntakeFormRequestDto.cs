using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Validated catalog-backed <c>collect</c> intake form request captured from <c>present_intake_form</c> (<c>SPEC-13</c> Sections 3 &amp; 5.1).
/// </summary>
/// <param name="TemplateIds">Distinct validated <see cref="IntakeQuestionCatalog"/> template identifiers.</param>
/// <param name="SurfaceSpec">Deterministic localized <see cref="UiSurfaceSpecDto"/> expanded from <see cref="IntakeQuestionCatalog"/>.</param>
public sealed record IntakeFormRequestDto(
    [property: JsonPropertyName("templateIds")] IReadOnlyList<string> TemplateIds,
    [property: JsonPropertyName("surfaceSpec")] UiSurfaceSpecDto SurfaceSpec);
