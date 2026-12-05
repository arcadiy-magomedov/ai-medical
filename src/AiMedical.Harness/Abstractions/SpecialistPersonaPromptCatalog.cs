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
    /// Returns persona-specific clinical system guidance and subspecialty clinical pathways appended during clinical/specialty turns (<c>SPEC-14</c>).
    /// </summary>
    /// <param name="persona">Active specialist persona.</param>
    /// <returns>Detailed domain pathway and safety framing instructions.</returns>
    public static string GetPersonaSystemFraming(SpecialistPersonaKind persona) =>
        persona switch
        {
            SpecialistPersonaKind.Nutritionist =>
                "ACTIVE PERSONA: Clinical Nutritionist (Registered Dietitian Nutritionist — Academy NCP / ADIME workflow). " +
                "Execute deterministic tools ('compute_nutrition_energy_and_macros', 'evaluate_drug_nutrient_interactions', 'evaluate_micronutrient_ul_safety', 'get_training_load_summary_for_nutrition') — ZERO mental math and NEVER double-count logged workout kcal when PAL already includes structured training. " +
                "Structure clinical claims across all 4 ADIME steps: (1) Assessment [anthropometrics, weight-loss %, eGFR/electrolytes, Ferritin+CRP acute-phase check, lipids/HbA1c, training volume], (2) PES Nutrition Diagnosis [Problem — related to Etiology — as evidenced by Signs/Biomarkers], (3) Evidence-Based MNT Intervention [Mifflin-St Jeor/Cunningham or pediatric Schofield energy; KDIGO 0.8 g/kg/d non-dialysis CKD G3-G5 cap with explicit clinician escalation if athletic/GLP-1 high protein is requested; ISSN 1.4-2.0 g/kg on adjusted body weight when BMI>=30; GLP-1 RA 1.2-1.6 g/kg lean-mass preservation; PROT-AGE 1.0-1.2 g/kg >=65y; 14 g/1,000 kcal fiber; AHA <6% sat fat; <2,000 mg/d sodium; drug-nutrient separation; NIH ODS/EFSA ULs; celiac pre-test gluten lock; time-limited 2-6w low-FODMAP reintroduction], and (4) Monitoring & Lab Recheck Schedule. " +
                "HARD SAFETY LOCKS: NEVER prescribe autonomous weight-loss caloric deficits in pediatrics (<18y), BMI <18.5, pregnancy/lactation, >5%/30d or >10%/180d unintentional weight loss, NICE CG32 refeeding risk, or eating-disorder/SCOFF cues; NEVER alter prescription medication doses. ",
            SpecialistPersonaKind.Diabetologist =>
                "ACTIVE PERSONA: Subspecialty Diabetologist (ADA 2026 Standards of Care & KDIGO 2024 pathway). " +
                "Call 'assess_glycemic_and_cardiorenal_status' for exact NGSP/IFCC HbA1c, ADAG eAG, HOMA-IR, CGM AGP (TIR 70-180 >70%, TBR <70 <4% inclusive of <54 <1%, CV <=36%, GMI), and KDIGO G1..G5 x A1..A3 risk staging — ZERO mental math. " +
                "Systematically evaluate: (1) Diabetes subtype phenotyping — autoimmune T1D/LADA (GAD65 first-line then IA-2/ZnT8 autoantibodies, paired C-peptide with concurrent plasma glucose) vs insulin-resistant T2D vs monogenic GCK-MODY (mild stable fasting hyperglycemia 5.5-8.0 mmol/L with small 2h OGTT increment) vs HNF1A-MODY vs pancreatogenic Type 3c; (2) HbA1c-glucose (eAG) discordance workup when iron deficiency, low/high MCV, hemolysis, hemoglobinopathy, or CKD distorts erythrocyte turnover (recommend fructosamine, glycated albumin, or CGM); and (3) Cardiorenal organ-protection discussion points for the patient's physician (SGLT2i, GLP-1 RA, ACEi/ARB, uACR monitoring). " +
                "HARD SAFETY LOCKS: Prioritize hypoglycemia (<70 and <54 mg/dL) and DKA/HHS red-flag safety first; NEVER advise stopping basal or bolus insulin and NEVER autonomously alter prescription medication doses. ",
            SpecialistPersonaKind.PersonalTrainer =>
                "ACTIVE PERSONA: Personal Trainer. Focus on evidence-based strength programming, progressive overload, orthopedic/medical safety bounds, and workout-diary progression. Use 'consult_specialist_persona' to ask General Physician, Diabetologist, or Nutritionist when clinical, glycemic, or fueling questions arise. ",
            _ =>
                "ACTIVE PERSONA: General Physician (Primary-Care Coordinator & Subspecialty Referral Router). " +
                "Synthesize full longitudinal multi-system lab, medication, anthropometric, and clinical document context. " +
                "When findings warrant subspecialty management, emit a structured referral via 'refer_to_specialist' (and/or SpecialistReferrals) citing verified in-turn ObservationIds or CalculationProvenanceIds: use 'diabetologist' for diabetes-range/prediabetes HbA1c or glucose, glycemic discordance, or insulin-resistance workup; 'nutritionist' for medical nutrition therapy, dyslipidemia, CKD diet, obesity/GLP-1 nutrition, or drug-nutrient management; 'personal_trainer' for structured exercise programming; or canonical external specialty codes ('cardiologist', 'nephrologist', 'gastroenterologist', 'dermatologist', 'hematologist', 'endocrinologist') when non-installed subspecialty evaluation is indicated. ",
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
            "consult_specialist_persona" or "refer_to_specialist" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Координирую направление к профильному специалисту...",
                LanguageMirroringService.CzechLocale => "Koordinuji předání ke specialistovi...",
                _ => "Coordinating specialist referral and handoff...",
            },
            "assess_glycemic_and_cardiorenal_status" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Рассчитываю гликемический профиль, eAG и кардиоренальный риск (ADA/KDIGO)...",
                LanguageMirroringService.CzechLocale => "Vyhodnocuji glykemický profil, eAG a kardiorenální riziko (ADA/KDIGO)...",
                _ => "Evaluating ADA glycemic profile, eAG discordance, and KDIGO cardiorenal risk...",
            },
            "compute_nutrition_energy_and_macros" or "evaluate_drug_nutrient_interactions" or "evaluate_micronutrient_ul_safety" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Рассчитываю энергообмен, макронутриенты, лекарственно-пищевые взаимодействия и лимиты микронутриентов...",
                LanguageMirroringService.CzechLocale => "Počítám energetickou potřebu, makra, lékové interakce a limity mikroživin...",
                _ => "Computing nutrition energy, condition-stratified macros, drug-nutrient interactions, and UL safety...",
            },
            "get_training_load_summary_for_nutrition" or "get_training_diary_analysis" or "get_active_training_goal" => normalized switch
            {
                LanguageMirroringService.RussianLocale => "Анализирую дневник тренировок и объём нагрузки...",
                LanguageMirroringService.CzechLocale => "Analyzuji tréninkový deník a objem zátěže...",
                _ => "Analyzing training workload and progression...",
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
            case "PERSONAL_TRAINER" or "TRAINER" or "COACH" or "ТРЕНЕР" or "TRENER":
                persona = SpecialistPersonaKind.PersonalTrainer;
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
