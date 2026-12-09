using System.Text.Json.Serialization;
using AiMedical.Domain.Primitives;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Server-injected patient and specialist context banner pinned at the top of every Mini App surface (<c>ADR-003</c>, <c>SPEC-13</c> Section 3).
/// </summary>
/// <param name="PatientDisplayName">Patient's display name (injected locally on <c>Bot.Host</c>, never exposed to cloud LLMs).</param>
/// <param name="ExactAgeLabel">Formatted chronological age badge (for example, <c>"6y"</c> or <c>"38y"</c>).</param>
/// <param name="ClinicalMode">Active <see cref="Primitives.ClinicalMode"/> (<c>pediatric</c> vs <c>adult</c>).</param>
/// <param name="PersonaTitle">Localized specialist persona title.</param>
/// <param name="Locale">Normalized two-letter locale (<c>en</c>, <c>ru</c>, <c>cs</c>).</param>
public sealed record PatientHeaderBadgeDto(
    [property: JsonPropertyName("patientDisplayName")] string PatientDisplayName,
    [property: JsonPropertyName("exactAgeLabel")] string ExactAgeLabel,
    [property: JsonPropertyName("clinicalMode")] ClinicalMode ClinicalMode,
    [property: JsonPropertyName("personaTitle")] string PersonaTitle,
    [property: JsonPropertyName("locale")] string Locale);
