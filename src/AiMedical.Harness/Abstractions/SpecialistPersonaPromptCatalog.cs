using AiMedical.Domain.Primitives;
using AiMedical.Harness.Localization;

namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Zero-emoji prompt framing and localized streaming stage labels for each local <see cref="SpecialistPersonaKind"/>.
/// </summary>
public static class SpecialistPersonaPromptCatalog
{
    /// <summary>
    /// Returns the localized display name for <paramref name="persona"/> (strictly emoji-free per ADR-012).
    /// </summary>
    /// <param name="persona">Target specialist persona.</param>
    /// <param name="locale">Normalized BCP-47 locale (<c>en</c>, <c>ru</c>, or <c>cs</c>).</param>
    /// <returns>Localized persona display title.</returns>
    public static string GetDisplayTitle(SpecialistPersonaKind persona, string locale) =>
        (LanguageMirroringService.NormalizeLocale(locale), persona) switch
        {
            (LanguageMirroringService.RussianLocale, SpecialistPersonaKind.GeneralPhysician) => "Терапевт (General Physician)",
            (LanguageMirroringService.RussianLocale, SpecialistPersonaKind.PersonalTrainer) => "Персональный тренер (Personal Trainer)",
            (LanguageMirroringService.RussianLocale, SpecialistPersonaKind.Nutritionist) => "Нутрициолог (Nutritionist)",
            (LanguageMirroringService.RussianLocale, SpecialistPersonaKind.Diabetologist) => "Диабетолог (Diabetologist)",
            (LanguageMirroringService.CzechLocale, SpecialistPersonaKind.GeneralPhysician) => "Praktický lékař (General Physician)",
            (LanguageMirroringService.CzechLocale, SpecialistPersonaKind.PersonalTrainer) => "Osobní trenér (Personal Trainer)",
            (LanguageMirroringService.CzechLocale, SpecialistPersonaKind.Nutritionist) => "Nutriční specialista (Nutritionist)",
            (LanguageMirroringService.CzechLocale, SpecialistPersonaKind.Diabetologist) => "Diabetolog (Diabetologist)",
            (_, SpecialistPersonaKind.PersonalTrainer) => "Personal Trainer",
            (_, SpecialistPersonaKind.Nutritionist) => "Nutritionist",
            (_, SpecialistPersonaKind.Diabetologist) => "Diabetologist",
            _ => "General Physician",
        };

    /// <summary>
    /// Returns persona-specific clinical system guidance appended during clinical/specialty turns.
    /// </summary>
    /// <param name="persona">Active specialist persona.</param>
    /// <returns>Concise domain framing sentence.</returns>
    public static string GetPersonaSystemFraming(SpecialistPersonaKind persona) =>
        persona switch
        {
            SpecialistPersonaKind.Nutritionist =>
                "ACTIVE PERSONA: Clinical Nutritionist. Focus on evidence-based dietary patterns, protein/carbohydrate/fiber/micronutrient alignment with the patient's labs and training load, hydration, and sustainable meal structure. Do not alter prescription medication doses; use 'consult_specialist_persona' to coordinate with General Physician, Diabetologist, or Personal Trainer when relevant. ",
            SpecialistPersonaKind.Diabetologist =>
                "ACTIVE PERSONA: Diabetologist. Focus on glycemic trends (HbA1c, fasting/postprandial glucose, CGM patterns), insulin resistance, hypoglycemia/hyperglycemia safety, cardiometabolic risk, and diabetes-safe nutrition/exercise coordination. Use 'consult_specialist_persona' to coordinate with General Physician, Nutritionist, or Personal Trainer when relevant. ",
            SpecialistPersonaKind.PersonalTrainer =>
                "ACTIVE PERSONA: Personal Trainer. Focus on evidence-based strength programming, progressive overload, orthopedic/medical safety bounds, and workout-diary progression. Use 'consult_specialist_persona' to ask General Physician, Diabetologist, or Nutritionist when clinical, glycemic, or fueling questions arise. ",
            _ =>
                "ACTIVE PERSONA: General Physician (primary care coordinator). Synthesize full longitudinal lab, medication, and document context; use 'consult_specialist_persona' to consult local Diabetologist, Nutritionist, or Personal Trainer personas when cross-specialty coordination improves the plan. ",
        };

    /// <summary>
    /// Maps a tool identifier to a safe, non-PHI localized streaming status message.
    /// </summary>
    /// <param name="toolName">Executed custom tool name.</param>
    /// <param name="locale">Normalized target locale.</param>
    /// <returns>Localized status line suitable for Telegram <c>sendMessageDraft</c>.</returns>
    public static string FormatToolStageLabel(string toolName, string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        return toolName switch
        {
            "get_lab_observations" or "get_clinical_document_excerpts" or "get_patient_clinical_snapshot" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Изучаю медицинскую карту и результаты анализов...",
                LanguageMirroringService.CzechLocale => "Procházím zdravotní dokumentaci a laboratorní výsledky...",
                _ => "Reviewing medical records and laboratory history...",
            },
            "search_biomedical_evidence" or "search_sports_medicine_evidence" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Проверяю клинические рекомендации и доказательную базу...",
                LanguageMirroringService.CzechLocale => "Ověřuji klinické doporučené postupy a odbornou literaturu...",
                _ => "Checking clinical guidelines and medical evidence...",
            },
            "consult_specialist_persona" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Консультируюсь с профильным локальным специалистом...",
                LanguageMirroringService.CzechLocale => "Konzultuji s lokálním specialistou...",
                _ => "Consulting local specialist persona...",
            },
            "get_training_diary_analysis" or "get_active_training_goal" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Анализирую дневник тренировок и цели...",
                LanguageMirroringService.CzechLocale => "Analyzuji tréninkový deník a cíle...",
                _ => "Analyzing training diary and progression...",
            },
            _ => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Выполняю расчёты и проверяю данные...",
                LanguageMirroringService.CzechLocale => "Provádím výpočty a kontroluji data...",
                _ => "Running clinical calculations and checks...",
            },
        };
    }

    /// <summary>
    /// Parses a natural-language or wire-format persona slug into a <see cref="SpecialistPersonaKind"/>.
    /// </summary>
    /// <param name="raw">Raw persona identifier or alias.</param>
    /// <param name="persona">Parsed persona enum value.</param>
    /// <returns><see langword="true"/> if recognized; otherwise, <see langword="false"/>.</returns>
    public static bool TryParsePersonaAlias(string? raw, out SpecialistPersonaKind persona)
    {
        persona = SpecialistPersonaKind.GeneralPhysician;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string token = raw.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');
        switch (token)
        {
            case "GENERAL_PHYSICIAN" or "GENERALIST" or "PHYSICIAN" or "GP" or "DOCTOR" or "CLINICAL" or "ТЕРАПЕВТ" or "ВРАЧ" or "LEKAR":
                persona = SpecialistPersonaKind.GeneralPhysician;
                return true;
            case "PERSONAL_TRAINER" or "TRAINER" or "COACH" or "ТРЕНЕР" or "TRENER":
                persona = SpecialistPersonaKind.PersonalTrainer;
                return true;
            case "NUTRITIONIST" or "NUTRITION" or "DIETITIAN" or "DIET" or "НУТРИЦИОЛОГ" or "ДИЕТОЛОГ" or "VYZIVA":
                persona = SpecialistPersonaKind.Nutritionist;
                return true;
            case "DIABETOLOGIST" or "DIABETES" or "ENDOCRINOLOGIST" or "ДИАБЕТОЛОГ" or "ЭНДОКРИНОЛОГ" or "DIABETOLOG":
                persona = SpecialistPersonaKind.Diabetologist;
                return true;
            default:
                return false;
        }
    }
}
