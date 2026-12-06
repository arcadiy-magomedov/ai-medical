using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Untrusted client payload submitted for a <c>collect</c> intake form (<c>SPEC-13</c> Section 4.1).
/// </summary>
/// <param name="Answers">Submitted field answers.</param>
/// <param name="SelectedBodyZones">Selected anatomical body-map zone codes.</param>
public sealed record RawIntakeSubmissionDto(
    [property: JsonPropertyName("answers")] IReadOnlyList<RawIntakeFieldAnswerDto>? Answers = null,
    [property: JsonPropertyName("selectedBodyZones")] IReadOnlyList<string>? SelectedBodyZones = null);
