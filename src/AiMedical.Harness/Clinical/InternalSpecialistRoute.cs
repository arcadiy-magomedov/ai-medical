using AiMedical.Domain.Primitives;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Result of deterministic <see cref="InternalSpecialistRouter"/> classification for a single clinical turn.
/// </summary>
/// <param name="PrimaryFocus">Selected primary specialist focus.</param>
/// <param name="IncludePediatrics">True whenever the patient is under 18 years old (<c>Age &lt; 18y</c>).</param>
/// <param name="DisplayTitleLocalized">Localized, emoji-free specialist display title for progress labels.</param>
public sealed record InternalSpecialistRoute(
    ClinicalSpecialistFocus PrimaryFocus,
    bool IncludePediatrics,
    string DisplayTitleLocalized)
{
    /// <summary>
    /// Maps this internal route to the corresponding <see cref="SpecialistPersonaKind"/> for baseline dossier hydration.
    /// </summary>
    /// <returns>The matching <see cref="SpecialistPersonaKind"/>.</returns>
    public SpecialistPersonaKind ToPersonaKind() =>
        PrimaryFocus switch
        {
            ClinicalSpecialistFocus.Diabetologist => SpecialistPersonaKind.Diabetologist,
            ClinicalSpecialistFocus.Nutritionist => SpecialistPersonaKind.Nutritionist,
            _ => SpecialistPersonaKind.GeneralPhysician,
        };

    /// <summary>
    /// Maps this internal route to the consulted <see cref="ClinicalSpecialistKind"/> list recorded in turn results and telemetry.
    /// </summary>
    /// <returns>Non-empty list of consulted <see cref="ClinicalSpecialistKind"/> values.</returns>
    public IReadOnlyList<ClinicalSpecialistKind> ToConsultedSpecialists()
    {
        List<ClinicalSpecialistKind> list =
        [
            PrimaryFocus switch
            {
                ClinicalSpecialistFocus.Dermatology => ClinicalSpecialistKind.DermatologyTrichology,
                ClinicalSpecialistFocus.Nutritionist or ClinicalSpecialistFocus.Gastroenterology => ClinicalSpecialistKind.GastroenterologyHepatobiliaryNutrition,
                _ => ClinicalSpecialistKind.EndocrinologyMetabolic,
            },
        ];

        if (IncludePediatrics && !list.Contains(ClinicalSpecialistKind.Pediatrics))
        {
            list.Add(ClinicalSpecialistKind.Pediatrics);
        }

        return list;
    }
}
