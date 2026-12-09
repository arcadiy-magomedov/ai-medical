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
            (LanguageMirroringService.RussianLocale, SpecialistPersonaKind.GeneralPhysician) => "Врач-консультант",
            (LanguageMirroringService.RussianLocale, SpecialistPersonaKind.Nutritionist) => "Клинический нутрициолог",
            (LanguageMirroringService.RussianLocale, SpecialistPersonaKind.Diabetologist) => "Диабетолог",
            (LanguageMirroringService.CzechLocale, SpecialistPersonaKind.GeneralPhysician) => "Lékařský konzultant",
            (LanguageMirroringService.CzechLocale, SpecialistPersonaKind.Nutritionist) => "Nutriční specialista",
            (LanguageMirroringService.CzechLocale, SpecialistPersonaKind.Diabetologist) => "Diabetolog",
            (_, SpecialistPersonaKind.Nutritionist) => "Clinical Nutritionist",
            (_, SpecialistPersonaKind.Diabetologist) => "Diabetologist",
            _ => "Medical Consultant",
        };

    /// <summary>
    /// Returns persona-specific clinical system guidance and subspecialty clinical pathways appended during clinical turns.
    /// </summary>
    /// <param name="persona">Active specialist persona.</param>
    /// <returns>Detailed domain pathway and safety framing instructions.</returns>
    public static string GetPersonaSystemFraming(SpecialistPersonaKind persona) =>
        persona switch
        {
            SpecialistPersonaKind.Nutritionist =>
                "ACTIVE SPECIALIST FOCUS: Clinical Nutritionist (Registered Dietitian Nutritionist — Academy NCP / ADIME workflow). " +
                "Execute deterministic tools ('compute_nutrition_energy_and_macros', 'evaluate_drug_nutrient_interactions', 'evaluate_micronutrient_ul_safety') — ZERO mental math. " +
                "Apply ADIME & MNT rules: Mifflin-St Jeor/Cunningham or pediatric Schofield energy, KDIGO 0.8 g/kg/d non-dialysis CKD G3-G5 cap (flagging clinician escalation if high protein requested), 14 g/1,000 kcal fiber, AHA <6% sat fat, <2,000 mg/d sodium, drug-nutrient separation, NIH ODS/EFSA ULs, celiac pre-test gluten lock, and time-limited low-FODMAP reintroduction. " +
                "HARD SAFETY LOCKS: NEVER prescribe autonomous weight-loss caloric deficits in pediatrics (<18y), BMI <18.5, pregnancy/lactation, >5%/30d or >10%/180d unintentional weight loss, NICE CG32 refeeding risk, or eating-disorder/SCOFF cues; NEVER alter prescription medication doses. ",
            SpecialistPersonaKind.Diabetologist =>
                "ACTIVE SPECIALIST FOCUS: Subspecialty Diabetologist (ADA 2026 Standards of Care & KDIGO 2024 pathway). " +
                "Call 'assess_glycemic_and_cardiorenal_status' for exact NGSP/IFCC HbA1c, ADAG eAG, HOMA-IR, CGM AGP (TIR 70-180 >70%, TBR <70 <4% inclusive of <54 <1%, CV <=36%, GMI), and KDIGO G1..G5 x A1..A3 risk staging — ZERO mental math. " +
                "Evaluate diabetes subtype phenotyping (T1D/LADA vs T2D vs GCK/HNF1A-MODY vs Type 3c), HbA1c-glucose (eAG) discordance (iron deficiency, MCV, hemolysis, CKD), and cardiorenal organ-protection discussion points for the patient's physician. " +
                "HARD SAFETY LOCKS: Prioritize hypoglycemia (<70 and <54 mg/dL) and DKA/HHS red-flag safety first; NEVER advise stopping basal or bolus insulin and NEVER autonomously alter prescription medication doses. ",
            _ =>
                "ACTIVE SPECIALIST FOCUS: General Physician (Primary-Care Medical Consultant). " +
                "Synthesize full longitudinal multi-system lab, medication, anthropometric, and clinical document context concisely and clearly. ",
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
            "get_lab_observations" or "get_clinical_document_excerpts" or "get_patient_clinical_snapshot" or "query_health_indicators" or "query_clinical_documents" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Изучаю медицинскую карту и результаты анализов...",
                LanguageMirroringService.CzechLocale => "Procházím zdravotní dokumentaci a laboratorní výsledky...",
                _ => "Reviewing medical records and laboratory history...",
            },
            "search_biomedical_evidence" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Проверяю клинические рекомендации и доказательную базу...",
                LanguageMirroringService.CzechLocale => "Ověřuji klinické doporučené postupy a odbornou literaturu...",
                _ => "Checking clinical guidelines and medical evidence...",
            },
            "assess_glycemic_and_cardiorenal_status" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Рассчитываю гликемический профиль, eAG и кардиоренальный риск...",
                LanguageMirroringService.CzechLocale => "Vyhodnocuji glykemický profil, eAG a kardiorenální riziko...",
                _ => "Evaluating glycemic profile, eAG discordance, and cardiorenal risk...",
            },
            "compute_nutrition_energy_and_macros" or "evaluate_drug_nutrient_interactions" or "evaluate_micronutrient_ul_safety" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Рассчитываю нутритивные показатели и взаимодействия...",
                LanguageMirroringService.CzechLocale => "Počítám nutriční ukazatele a lékové interakce...",
                _ => "Computing nutrition targets, drug-nutrient interactions, and safety limits...",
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
    /// Normalizes a requested specialty code or localized specialty name into a canonical lowercase <c>snake_case</c> code (<c>SPEC-14</c>).
    /// </summary>
    /// <param name="raw">Raw specialty code or name.</param>
    /// <returns>Canonical lowercase <c>snake_case</c> specialty code.</returns>
    public static string NormalizeRequestedSpecialtyCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string token = raw.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');
        return token switch
        {
            "DIABETOLOGIST" or "DIABETOLOGY" or "DIABETES" or "ДИАБЕТОЛОГ" or "DIABETOLOG" => "diabetologist",
            "NUTRITIONIST" or "CLINICAL_NUTRITIONIST" or "DIETITIAN" or "RDN" or "NUTRITION" or "НУТРИЦИОЛОГ" or "ДИЕТОЛОГ" or "NUTRICNI_SPECIALISTA" => "nutritionist",
            "PERSONAL_TRAINER" or "TRAINER" or "EXERCISE_PHYSIOLOGIST" or "ТРЕНЕР" or "OSOBNI_TRENER" => "personal_trainer",
            "GENERAL_PHYSICIAN" or "GP" or "ТЕРАПЕВТ" or "PRAKTICKY_LEKAR" => "general_physician",
            "CARDIOLOGIST" or "CARDIOLOGY" or "КАРДИОЛОГ" or "KARDIOLOG" => "cardiologist",
            "NEPHROLOGIST" or "NEPHROLOGY" or "НЕФРОЛОГ" or "NEFROLOG" => "nephrologist",
            "GASTROENTEROLOGIST" or "GASTROENTEROLOGY" or "ГАСТРОЭНТЕРОЛОГ" or "GASTROENTEROLOG" => "gastroenterologist",
            "DERMATOLOGIST" or "DERMATOLOGY" or "ДЕРМАТОЛОГ" or "DERMATOLOG" => "dermatologist",
            "HEMATOLOGIST" or "HEMATOLOGY" or "ГЕМАТОЛОГ" or "HEMATOLOG" => "hematologist",
            "ENDOCRINOLOGIST" or "ENDOCRINOLOGY" or "ЭНДОКРИНОЛОГ" or "ENDOKRINOLOG" => "endocrinologist",
            "NEUROLOGIST" or "NEUROLOGY" or "НЕВРОЛОГ" or "NEUROLOG" => "neurologist",
            "RHEUMATOLOGIST" or "RHEUMATOLOGY" or "РЕВМАТОЛОГ" or "REVMATOLOG" => "rheumatologist",
            "PULMONOLOGIST" or "PULMONOLOGY" or "ПУЛЬМОНОЛОГ" or "PNEUMOLOG" => "pulmonologist",
            _ => SanitizeAsciiSlug(raw),
        };
    }

    private static string SanitizeAsciiSlug(string raw)
    {
        Span<char> buffer = stackalloc char[Math.Min(raw.Length, 64)];
        int written = 0;
        bool prevUnderscore = false;
        foreach (char ch in raw.Trim())
        {
            if (written >= buffer.Length)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(ch))
            {
                buffer[written++] = char.ToLowerInvariant(ch);
                prevUnderscore = false;
            }
            else if (!prevUnderscore && written > 0)
            {
                buffer[written++] = '_';
                prevUnderscore = true;
            }
        }

        if (written > 0 && buffer[written - 1] == '_')
        {
            written--;
        }

        return written > 0 ? new string(buffer[..written]) : "specialist";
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
            case "NUTRITIONIST" or "NUTRITION" or "DIETITIAN" or "DIET" or "RDN" or "НУТРИЦИОЛОГ" or "ДИЕТОЛОГ" or "VYZIVA" or "NUTRICNI_SPECIALISTA":
                persona = SpecialistPersonaKind.Nutritionist;
                return true;
            case "DIABETOLOGIST" or "DIABETES" or "ДИАБЕТОЛОГ" or "DIABETOLOG":
                persona = SpecialistPersonaKind.Diabetologist;
                return true;
            default:
                return false;
        }
    }
}
