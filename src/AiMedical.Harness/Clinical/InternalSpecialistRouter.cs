using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Localization;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Pure deterministic C# multilingual clinical specialist router (zero extra LLM calls) inspecting user prompt text,
/// attached clinical images, patient age, and vault laboratory abnormalities to select one focused specialist pathway.
/// </summary>
public static class InternalSpecialistRouter
{
    private const string ConciseChatOutputContract =
        "RESPONSE STYLE CONTRACT: Write concise, scannable chat responses suitable for Telegram: " +
        "(1) a brief direct answer/summary (1-2 sentences), (2) 3-6 crisp bullet points with key findings and exact numbers/units, " +
        "and (3) clear practical next steps. Target ~150-350 words total unless the user explicitly asks for a comprehensive or detailed report. " +
        "Keep every ClinicalClaimDto tight, high-signal, and non-repetitive; do not dump boilerplate headers or repeat unchanged normal values. ";

    private static readonly string[] _diabetologyKeywords =
    [
        "hba1c", "a1c", "glycated", "glucose", "glycemic", "diabetes", "diabetic", "prediabetes",
        "insulin", "homa-ir", "homa ir", "cgm", "agp", "c-peptide", "mody", "lada", "metformin",
        "hyperglycemia", "hypoglycemia", "fasting sugar", "blood sugar", "ketones", "dka",
        "диабет", "гликирован", "глюкоз", "инсулин", "сахар в крови", "преддиабет", "метформин", "гликеми",
        "cukrovk", "glykovan", "glukóz", "glukoz", "inzulín", "inzulin", "prediabetes",
        "blutzucker", "glucemia", "glycémie", "діабет", "цукор", "glikemi",
    ];

    private static readonly string[] _nutritionKeywords =
    [
        "diet", "nutrition", "nutritionist", "dietitian", "calorie", "calories", "kcal", "macro", "macros",
        "protein", "carbohydrate", "carbs", "meal plan", "eating", "vitamin", "supplement", "micronutrient",
        "weight loss", "weight gain", "fat loss", "fiber", "sodium", "saturated fat", "fodmap", "iron intake",
        "диет", "питан", "калори", "ккал", "белок", "белк", "углевод", "нутриц", "рацион", "витамин", "добавк", "похуден",
        "výživ", "vyziv", "jídelníček", "jidelnicek", "kalori", "bílkovin", "bilkovin", "strav", "doplňk",
        "ernährung", "nutrición", "régime", "харчуван", "dieta", "odżywian",
    ];

    private static readonly string[] _dermatologyKeywords =
    [
        "rash", "skin", "acne", "eczema", "dermatitis", "psoriasis", "hives", "urticaria", "itch", "itching",
        "mole", "lesion", "perioral", "rosacea", "hair loss", "alopecia", "telogen", "dandruff", "tinea", "blister", "erythema",
        "сып", "кож", "прыщ", "акне", "экзем", "дерматит", "псориаз", "крапивниц", "зуд", "родинк", "высыпани", "волос", "алопец", "покраснени",
        "vyrážk", "vyrazk", "kůž", "kuz", "ekzém", "ekzem", "svěděn", "sveden", "akné", "vypadávání vlas",
        "hautausschlag", "erupción", "éruption", "висип", "шкір", "wysypk", "skór",
    ];

    private static readonly string[] _gastroenterologyKeywords =
    [
        "stomach", "abdominal", "abdomen", "reflux", "gerd", "heartburn", "gastritis", "ulcer", "celiac", "gluten",
        "bloating", "diarrhea", "constipation", "ibs", "liver", "bilirubin", "hepatitis", "gallbladder", "pancreas", "nausea", "stool",
        "живот", "желуд", "изжог", "гастрит", "язв", "целиаки", "глютен", "вздути", "диаре", "понос", "запор", "срк", "печен", "билирубин", "желчн", "тошнот", "стул",
        "žalud", "zalud", "břich", "brich", "pálení žáhy", "celiak", "játr", "jatr", "průjem", "prujem", "zácp", "zacp",
        "magen", "bauch", "estómago", "estomac", "шлун", "печінк", "żołąd", "wątro",
    ];

    /// <summary>
    /// Deterministically selects the primary specialist focus and pediatric overlay for a clinical turn.
    /// </summary>
    /// <param name="userMessage">Raw user message text.</param>
    /// <param name="currentAge">Patient's exact chronological age.</param>
    /// <param name="ledger">Hydrated in-turn clinical ledger.</param>
    /// <param name="hasImageAttachments">True when one or more clinical images are attached.</param>
    /// <param name="targetLocale">Normalized BCP-47 user turn locale.</param>
    /// <param name="preferredPersona">Optional explicit specialist persona hint.</param>
    /// <returns>A deterministic <see cref="InternalSpecialistRoute"/>.</returns>
    public static InternalSpecialistRoute Route(
        string? userMessage,
        ExactClinicalAge currentAge,
        ClinicalTurnLedger ledger,
        bool hasImageAttachments,
        string targetLocale,
        SpecialistPersonaKind? preferredPersona = null)
    {
        ArgumentNullException.ThrowIfNull(currentAge);
        ArgumentNullException.ThrowIfNull(ledger);

        ClinicalSpecialistFocus focus = ResolvePrimaryFocus(userMessage, ledger, hasImageAttachments, preferredPersona);
        string title = GetDisplayTitle(focus, currentAge.IsPediatric, targetLocale);
        return new InternalSpecialistRoute(focus, currentAge.IsPediatric, title);
    }

    /// <summary>
    /// Returns the localized, emoji-free specialist display title for streaming progress notices.
    /// </summary>
    /// <param name="focus">Selected primary specialist focus.</param>
    /// <param name="includePediatrics">True when pediatric mode (<c>&lt;18y</c>) is active.</param>
    /// <param name="locale">Target BCP-47 locale.</param>
    /// <returns>Localized specialist display title.</returns>
    public static string GetDisplayTitle(ClinicalSpecialistFocus focus, bool includePediatrics, string locale)
    {
        string norm = LanguageMirroringService.NormalizeLocale(locale);
        string primary = (norm, focus) switch
        {
            (LanguageMirroringService.RussianLocale, ClinicalSpecialistFocus.Diabetologist) => "Диабетолог",
            (LanguageMirroringService.RussianLocale, ClinicalSpecialistFocus.Nutritionist) => "Клинический нутрициолог",
            (LanguageMirroringService.RussianLocale, ClinicalSpecialistFocus.Dermatology) => "Дерматолог",
            (LanguageMirroringService.RussianLocale, ClinicalSpecialistFocus.Gastroenterology) => "Гастроэнтеролог",
            (LanguageMirroringService.RussianLocale, _) => "Врач-консультант",
            (LanguageMirroringService.CzechLocale, ClinicalSpecialistFocus.Diabetologist) => "Diabetolog",
            (LanguageMirroringService.CzechLocale, ClinicalSpecialistFocus.Nutritionist) => "Nutriční specialista",
            (LanguageMirroringService.CzechLocale, ClinicalSpecialistFocus.Dermatology) => "Dermatolog",
            (LanguageMirroringService.CzechLocale, ClinicalSpecialistFocus.Gastroenterology) => "Gastroenterolog",
            (LanguageMirroringService.CzechLocale, _) => "Lékařský konzultant",
            (_, ClinicalSpecialistFocus.Diabetologist) => "Diabetologist",
            (_, ClinicalSpecialistFocus.Nutritionist) => "Clinical Nutritionist",
            (_, ClinicalSpecialistFocus.Dermatology) => "Dermatologist",
            (_, ClinicalSpecialistFocus.Gastroenterology) => "Gastroenterologist",
            _ => "Medical Consultant",
        };

        if (!includePediatrics)
        {
            return primary;
        }

        string pedSuffix = norm switch
        {
            LanguageMirroringService.RussianLocale => " + Педиатр (<18)",
            LanguageMirroringService.CzechLocale => " + Pediatrie (<18)",
            _ => " + Pediatrics (<18y)",
        };
        return primary + pedSuffix;
    }

    /// <summary>
    /// Builds focused single-call specialist system instructions combining domain pathway rules,
    /// automatic <c>&lt;18y</c> pediatrics guardrails, concise output rules, citation rules, and tone rules.
    /// </summary>
    /// <param name="route">Deterministic specialist route.</param>
    /// <param name="profile">Bound patient profile.</param>
    /// <param name="currentAge">Exact chronological age.</param>
    /// <param name="locale">Detected user turn locale.</param>
    /// <param name="hasImageAttachments">True when images are attached.</param>
    /// <returns>Complete system instruction string for the single consultation LLM call.</returns>
    public static string BuildFocusedSystemInstructions(
        InternalSpecialistRoute route,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        string locale,
        bool hasImageAttachments)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(currentAge);

        string header = string.Create(
            CultureInfo.InvariantCulture,
            $"You are an AI Medical Consultant acting with internal specialist focus '{route.PrimaryFocus}' (PatientMode={currentAge.Mode}, Age={currentAge.Years}y, DemographicsConfirmed={profile.IsDemographicsConfirmed}). " +
            $"Output 100% in locale '{locale}' and set DetectedLocale = '{locale}'. ");

        string pathway = GetPathwayInstructions(route.PrimaryFocus);
        string pediatricsOverlay = route.IncludePediatrics
            ? "MANDATORY PEDIATRICS (<18y) OVERLAY: enforce CALIPER age/Tanner intervals (including physiological osteoblastic ALP elevation), Bedside Schwartz eGFR (NEVER adult CKD-EPI or FIB-4), WHO/CDC growth Z-scores, and weight-based mg/kg dosing ceilings; NEVER prescribe autonomous weight-loss caloric deficits. "
            : string.Empty;
        string visionRule = hasImageAttachments
            ? "ATTACHED CLINICAL IMAGE RULE: inspect visible morphology, distribution, borders, scaling/vesicles/crusting directly, ground visual claims by citing 'doc-<uuid>' from VerifiedClinicalDocuments in CalculationProvenanceIds, state 2D photo limitations clearly, NEVER perform biometric facial recognition, and flag mucosal, airway, purpuric, or periorbital red flags for urgent care. "
            : string.Empty;
        string demographicRule = profile.IsDemographicsConfirmed
            ? "If the user shares allergies, chronic conditions, or biological sex, call 'update_patient_demographics' (confirmed DateOfBirth is immutable). "
            : "If the user shares birth date, age, biological sex, allergies, or chronic conditions, call 'update_patient_demographics'; ask for age/DOB and sex ONLY when clinically relevant. ";
        string groundingRule =
            "GROUNDING & TOOL RULES: ZERO mental math — use deterministic calculator and query tools when computing values. " +
            "Every ClinicalClaimDto MUST cite valid in-turn LabObservationIds (or v3 observation UUIDs), CalculationProvenanceIds (including 'obs:<uuid>', 'doc-<uuid>'/'doc:<uuid>' for VerifiedClinicalDocuments text, and 'intake-<uuid>' STRICTLY on 'patient_observation' claims), and/or EvidenceChunkIds from the ledger. " +
            "Address contradicted user misconceptions directly and non-sycophantically via PremiseEvaluation. " +
            "Never mention slash commands, Forum Topics, or multi-step wizards. ";

        return header + pathway + pediatricsOverlay + visionRule + ConciseChatOutputContract + demographicRule + groundingRule + SafetyDisclaimers.ProfessionalPlainTextToneRule;
    }

    /// <summary>
    /// Builds up to two canonical English PHI-free biomedical evidence queries for fast deterministic prefetching.
    /// </summary>
    /// <param name="route">Selected internal specialist route.</param>
    /// <param name="ledger">Hydrated turn ledger.</param>
    /// <returns>Zero to two PHI-free English evidence query strings.</returns>
    public static IReadOnlyList<string> BuildDeterministicEvidenceQueries(
        InternalSpecialistRoute route,
        ClinicalTurnLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(ledger);

        List<string> queries = [];
        foreach (LabObservationRecord obs in ledger.ObservationsById.Values
            .Where(static o => o.EvaluatedAbnormalFlag != LabAbnormalityClassification.Normal && !string.IsNullOrWhiteSpace(o.CanonicalAnalyteNameEn))
            .Take(2))
        {
            string direction = obs.EvaluatedAbnormalFlag is LabAbnormalityClassification.Low or LabAbnormalityClassification.CriticalPanicLow
                ? "low"
                : "elevated";
            queries.Add($"{direction} {obs.CanonicalAnalyteNameEn} clinical guideline");
        }

        if (queries.Count == 0)
        {
            string topic = route.PrimaryFocus switch
            {
                ClinicalSpecialistFocus.Diabetologist => "ADA diabetes glycemic management HbA1c guideline",
                ClinicalSpecialistFocus.Nutritionist => "clinical medical nutrition therapy guideline",
                ClinicalSpecialistFocus.Dermatology => "dermatology rash differential diagnosis guideline",
                ClinicalSpecialistFocus.Gastroenterology => "gastroenterology differential diagnosis clinical guideline",
                _ => string.Empty,
            };

            if (!string.IsNullOrEmpty(topic))
            {
                queries.Add(topic);
            }
        }

        return queries;
    }

    private static ClinicalSpecialistFocus ResolvePrimaryFocus(
        string? userMessage,
        ClinicalTurnLedger ledger,
        bool hasImageAttachments,
        SpecialistPersonaKind? preferredPersona)
    {
        string normalized = (userMessage ?? string.Empty).Trim();
        int diabScore = CountKeywordHits(normalized, _diabetologyKeywords);
        int nutrScore = CountKeywordHits(normalized, _nutritionKeywords);
        int dermScore = CountKeywordHits(normalized, _dermatologyKeywords) + (hasImageAttachments ? 2 : 0);
        int gastroScore = CountKeywordHits(normalized, _gastroenterologyKeywords);

        (ClinicalSpecialistFocus Focus, int Score) best = SelectHighestScore(diabScore, nutrScore, dermScore, gastroScore);
        if (best.Score > 0)
        {
            return best.Focus;
        }

        if (preferredPersona == SpecialistPersonaKind.Diabetologist)
        {
            return ClinicalSpecialistFocus.Diabetologist;
        }

        if (preferredPersona == SpecialistPersonaKind.Nutritionist)
        {
            return ClinicalSpecialistFocus.Nutritionist;
        }

        return InferFocusFromAbnormalLabs(ledger);
    }

    private static (ClinicalSpecialistFocus Focus, int Score) SelectHighestScore(int diab, int nutr, int derm, int gastro)
    {
        (ClinicalSpecialistFocus Focus, int Score) best = (ClinicalSpecialistFocus.GeneralPhysician, 0);
        if (diab > best.Score)
        {
            best = (ClinicalSpecialistFocus.Diabetologist, diab);
        }

        if (nutr > best.Score)
        {
            best = (ClinicalSpecialistFocus.Nutritionist, nutr);
        }

        if (derm > best.Score)
        {
            best = (ClinicalSpecialistFocus.Dermatology, derm);
        }

        if (gastro > best.Score)
        {
            best = (ClinicalSpecialistFocus.Gastroenterology, gastro);
        }

        return best;
    }

    private static ClinicalSpecialistFocus InferFocusFromAbnormalLabs(ClinicalTurnLedger ledger)
    {
        List<LabObservationRecord> abnormal = ledger.ObservationsById.Values
            .Where(static o => o.EvaluatedAbnormalFlag != LabAbnormalityClassification.Normal)
            .ToList();
        if (abnormal.Count == 0)
        {
            return ClinicalSpecialistFocus.GeneralPhysician;
        }

        bool allGlycemic = abnormal.All(static o => o.LoincCode?.Value is "4548-4" or "59261-8" or "1558-6" or "2345-7" or "2339-0" or "20448-7");
        return allGlycemic ? ClinicalSpecialistFocus.Diabetologist : ClinicalSpecialistFocus.GeneralPhysician;
    }

    private static int CountKeywordHits(string text, string[] keywords) =>
        string.IsNullOrEmpty(text)
            ? 0
            : keywords.Count(kw => text.Contains(kw, StringComparison.OrdinalIgnoreCase));

    private static string GetPathwayInstructions(ClinicalSpecialistFocus focus) =>
        focus switch
        {
            ClinicalSpecialistFocus.Diabetologist =>
                "SPECIALIST PATHWAY — DIABETOLOGIST (ADA 2026 & KDIGO 2024): use 'assess_glycemic_and_cardiorenal_status' for NGSP/IFCC HbA1c, ADAG eAG vs measured glucose discordance (iron deficiency, MCV, hemolysis, CKD), HOMA-IR, CGM AGP (TIR/TBR/CV/GMI), and KDIGO G1..G5 x A1..A3 risk staging; contrast T1D/LADA (GAD65/IA-2/ZnT8, paired C-peptide + glucose) vs T2D vs GCK/HNF1A-MODY vs Type 3c; NEVER advise stopping insulin or autonomously altering prescription doses. ",
            ClinicalSpecialistFocus.Nutritionist =>
                "SPECIALIST PATHWAY — CLINICAL NUTRITIONIST (Academy NCP / ADIME & MNT): use 'compute_nutrition_energy_and_macros', 'evaluate_drug_nutrient_interactions', and 'evaluate_micronutrient_ul_safety'; enforce KDIGO 0.8 g/kg/d non-dialysis CKD G3-G5 cap (flagging clinician review if high protein requested), 14 g/1,000 kcal fiber, AHA <6% sat fat, <2,000 mg/d sodium, NIH ODS/EFSA ULs, Ferritin+CRP acute-phase check, celiac pre-test gluten lock, and NICE CG32/malnutrition/eating-disorder safety blocks; NEVER prescribe autonomous caloric deficits in <18y, BMI <18.5, pregnancy, or refeeding risk. ",
            ClinicalSpecialistFocus.Dermatology =>
                "SPECIALIST PATHWAY — DERMATOLOGY & TRICHOLOGY: differentiate contact/atopic dermatitis, urticaria/angioedema, infectious eruptions (impetigo, cellulitis, tinea, HSV/VZV ophthalmic warning), drug exanthems against ActiveMedications/KnownAllergies, perioral dermatitis (topical/inhaled steroid rebound hazard) vs rosacea/acne, telogen effluvium vs AGA, and Biotin lab immunoassay hold warnings; flag mucosal, airway, purpuric, or periorbital red flags for urgent care. ",
            ClinicalSpecialistFocus.Gastroenterology =>
                "SPECIALIST PATHWAY — GASTROENTEROLOGY & HEPATOBILIARY: evaluate celiac pre-test gluten lock (tTG-IgA + total IgA), bile acid diarrhea vs IBS/time-limited low-FODMAP reintroduction, hepatobiliary pattern (ALT/AST/ALP/GGT/bilirubin, R-factor, FIB-4 in adults only), Ferritin+CRP acute-phase check, and GI alarm features (melena, hematemesis, dysphagia, unexplained weight loss). ",
            _ =>
                "SPECIALIST PATHWAY — GENERAL PHYSICIAN: synthesize longitudinal labs, VerifiedClinicalDocuments excerpts, medications, anthropometrics, and symptoms across systems; check Biotin/supplement lab interferences, age/sex reference intervals, eGFR, lipids (ApoB/Non-HDL-C), and highlight clear clinician follow-up questions. ",
        };
}
