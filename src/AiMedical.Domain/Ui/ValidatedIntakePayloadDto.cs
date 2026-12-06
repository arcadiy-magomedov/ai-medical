using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Validated structured intake payload stored in <c>patient_intake_submissions.validated_answers_json</c>.
/// </summary>
/// <param name="Answers">Validated field answers.</param>
/// <param name="SelectedBodyZones">Validated anatomical body-map zones.</param>
/// <param name="FreeformFallbackText">Optional PII-scrubbed chat fallback reply when <c>source_channel = 'chat_fallback'</c>.</param>
public sealed record ValidatedIntakePayloadDto(
    [property: JsonPropertyName("answers")] IReadOnlyList<ValidatedIntakeAnswerItemDto> Answers,
    [property: JsonPropertyName("selectedBodyZones")] IReadOnlyList<string> SelectedBodyZones,
    [property: JsonPropertyName("freeformFallbackText")] string? FreeformFallbackText = null);
