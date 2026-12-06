using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Localization;

namespace AiMedical.Bot.Host.MiniApp.Projectors;

/// <summary>
/// Server-side factory building <see cref="PatientHeaderBadgeDto"/> locally on <c>AiMedical.Bot.Host</c>
/// (<c>ADR-003</c>, <c>SPEC-13</c> Section 3 — civil display names never traverse cloud LLM prompts).
/// </summary>
internal static class PatientHeaderBadgeFactory
{
    /// <summary>
    /// Creates a localized <see cref="PatientHeaderBadgeDto"/> for a verified <see cref="PatientProfile"/> and <see cref="TopicPurpose"/>.
    /// </summary>
    public static PatientHeaderBadgeDto Create(
        PatientProfile patient,
        ExactClinicalAge age,
        TopicPurpose purpose,
        string locale,
        SpecialistPersonaKind? explicitPersona = null)
    {
        ArgumentNullException.ThrowIfNull(patient);
        ArgumentNullException.ThrowIfNull(age);

        string normLocale = LanguageMirroringService.NormalizeLocale(locale);
        SpecialistPersonaKind persona = explicitPersona ?? ResolvePersonaFromPurpose(purpose);
        string personaTitle = SpecialistPersonaPromptCatalog.GetDisplayTitle(persona, normLocale);
        string ageLabel = age.Years == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{age.Months}m")
            : string.Create(CultureInfo.InvariantCulture, $"{age.Years}y");

        return new PatientHeaderBadgeDto(
            PatientDisplayName: patient.DisplayName,
            ExactAgeLabel: ageLabel,
            ClinicalMode: age.Mode,
            PersonaTitle: personaTitle,
            Locale: normLocale);
    }

    private static SpecialistPersonaKind ResolvePersonaFromPurpose(TopicPurpose purpose) =>
        purpose switch
        {
            TopicPurpose.PersonalTrainer => SpecialistPersonaKind.PersonalTrainer,
            TopicPurpose.Nutritionist => SpecialistPersonaKind.Nutritionist,
            TopicPurpose.Diabetologist => SpecialistPersonaKind.Diabetologist,
            _ => SpecialistPersonaKind.GeneralPhysician,
        };
}
