using System.Collections.Frozen;
using System.Globalization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Closed server-owned multilingual (<c>EN</c> / <c>RU</c> / <c>CS</c>) intake question and anatomical zone catalog (<c>SPEC-13</c> Sections 3 &amp; 4.1, <c>F1</c>, <c>F20</c>).
/// Models select template IDs only — 100% of labels, options, units, and bounds come from audited C# templates.
/// </summary>
public static class IntakeQuestionCatalog
{
    /// <summary>Maximum fields allowed in a single <see cref="FormGroupBlockDto"/>.</summary>
    public const int MaxFieldsPerForm = 15;

    /// <summary>Template ID for symptom onset date, duration, and course.</summary>
    public const string SymptomOnset = "symptom_onset";

    /// <summary>Template ID for 0–10 symptom severity scale.</summary>
    public const string SeverityScale = "severity_scale";

    /// <summary>Template ID for anatomical body-map zone selector.</summary>
    public const string BodyMap = "body_map";

    /// <summary>Template ID for fever, measured temperature (Cel), and acute respiratory/angioedema screening.</summary>
    public const string FeverCheck = "fever_check";

    /// <summary>Template ID for pruritus intensity and pain/sensory quality.</summary>
    public const string PruritusPain = "pruritus_pain";

    /// <summary>Template ID for recent topical/environmental exposures.</summary>
    public const string RecentExposuresTopicals = "recent_exposures_topicals";

    /// <summary>Template ID for active oral/topical medications and supplements.</summary>
    public const string CurrentMedications = "current_medications";

    /// <summary>Template ID for weekly training schedule and available equipment.</summary>
    public const string TrainingScheduleEquipment = "training_schedule_equipment";

    /// <summary>
    /// Closed set of all valid template identifiers accepted by <c>present_intake_form</c>.
    /// </summary>
    public static FrozenSet<string> AllowedTemplateIds { get; } = new[]
    {
        SymptomOnset,
        SeverityScale,
        BodyMap,
        FeverCheck,
        PruritusPain,
        RecentExposuresTopicals,
        CurrentMedications,
        TrainingScheduleEquipment,
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Closed set of 27 anatomical body-map zone identifiers (<c>SPEC-13</c> Section 4.1).
    /// </summary>
    public static IReadOnlyList<string> CanonicalBodyZones { get; } =
    [
        "scalp", "face_perioral", "face_cheeks_forehead", "eyes_periorbital", "ears",
        "neck_anterior", "chest", "abdomen_ruq", "abdomen_luq", "abdomen_rlq", "abdomen_llq",
        "upper_back", "lower_back", "shoulder_l", "shoulder_r", "arm_forearm_l", "arm_forearm_r",
        "hand_l", "hand_r", "hip_glute_l", "hip_glute_r", "thigh_knee_l", "thigh_knee_r",
        "calf_ankle_l", "calf_ankle_r", "foot_l", "foot_r",
    ];

    /// <summary>
    /// Fast lookup set for <see cref="CanonicalBodyZones"/>.
    /// </summary>
    public static FrozenSet<string> AllowedBodyZoneSet { get; } =
        CanonicalBodyZones.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Validates and expands catalog template IDs into a localized <see cref="UiSurfaceSpecDto"/> (<c>mode = collect</c>).
    /// </summary>
    /// <param name="templateIds">Requested catalog template IDs (<c>1..8</c>).</param>
    /// <param name="locale">Target locale (<c>en</c>, <c>ru</c>, <c>cs</c>).</param>
    /// <param name="isPediatric">Server-verified pediatric status (<c>Age &lt; 18y</c>).</param>
    /// <param name="referenceToday">Server reference date for <c>local_date</c> bounds.</param>
    /// <returns>Deterministic, model-prose-free <see cref="UiSurfaceSpecDto"/>.</returns>
    public static UiSurfaceSpecDto BuildCollectSurface(
        IReadOnlyList<string> templateIds,
        string locale,
        bool isPediatric,
        DateOnly referenceToday)
    {
        ArgumentNullException.ThrowIfNull(templateIds);
        string lang = NormalizeLocale(locale);
        List<string> distinct = ValidateTemplateSelection(templateIds);

        List<IntakeFieldSpecDto> fields = [];
        bool includeBodyMap = false;

        foreach (string templateId in distinct)
        {
            if (string.Equals(templateId, BodyMap, StringComparison.Ordinal))
            {
                includeBodyMap = true;
                continue;
            }

            AppendFieldsForTemplate(templateId, lang, referenceToday, fields);
        }

        if (fields.Count > MaxFieldsPerForm)
        {
            fields.RemoveRange(MaxFieldsPerForm, fields.Count - MaxFieldsPerForm);
        }

        FormGroupBlockDto? formGroup = fields.Count > 0
            ? new FormGroupBlockDto("intake_questions", Localize(lang, "Structured Symptom & History Check", "Структурированный опрос симптомов", "Strukturovaný dotazník příznaků"), fields)
            : null;

        BodySilhouetteKind silhouette = isPediatric ? BodySilhouetteKind.Pediatric : BodySilhouetteKind.Adult;
        BodyMapSelectorBlockDto? bodyMap = includeBodyMap
            ? new BodyMapSelectorBlockDto(
                BlockId: "intake_body_map",
                TitleLocalized: Localize(lang, "Affected Body Regions", "Области проявлений на теле", "Postižené oblasti těla"),
                Silhouette: silhouette,
                AllowedZones: CanonicalBodyZones,
                MaxSelections: 12)
            : null;

        return new UiSurfaceSpecDto(
            Mode: UiSurfaceMode.Collect,
            PrimaryKind: UiPrimaryKind.IntakeForm,
            TitleLocalized: Localize(lang, "Clinical & Coaching Intake", "Анкета уточнения симптомов", "Vstupní klinický dotazník"),
            SubmitButtonLabelLocalized: Localize(lang, "Submit Answers", "Отправить ответы", "Odeslat odpovědi"),
            FormGroup: formGroup,
            BodyMapSelector: bodyMap);
    }

    private static List<string> ValidateTemplateSelection(IReadOnlyList<string> templateIds)
    {
        List<string> distinct = [];
        foreach (string raw in templateIds)
        {
            string trimmed = raw?.Trim() ?? string.Empty;
            if (!AllowedTemplateIds.Contains(trimmed))
            {
                throw new ArgumentException($"Unknown or disallowed intake template_id '{raw}'.", nameof(templateIds));
            }

            if (!distinct.Contains(trimmed, StringComparer.Ordinal))
            {
                distinct.Add(trimmed);
            }
        }

        if (distinct.Count == 0)
        {
            throw new ArgumentException("At least one valid intake template_id is required.", nameof(templateIds));
        }

        return distinct;
    }

    private static void AppendFieldsForTemplate(
        string templateId,
        string lang,
        DateOnly today,
        List<IntakeFieldSpecDto> fields)
    {
        switch (templateId)
        {
            case SymptomOnset:
                AppendSymptomOnsetFields(lang, today, fields);
                break;
            case SeverityScale:
                fields.Add(CreateScaleField("severity_0_10", SeverityScale, lang,
                    Localize(lang, "Overall symptom / pain intensity (0–10)", "Выраженность симптомов / боли (0–10)", "Intenzita příznaků / bolesti (0–10)"),
                    Localize(lang, "0 — None", "0 — Нет", "0 — Žádná"),
                    Localize(lang, "10 — Worst imaginable", "10 — Нестерпимая", "10 — Nesnesitelná")));
                break;
            case FeverCheck:
                AppendFeverCheckFields(lang, fields);
                break;
            case PruritusPain:
                AppendPruritusPainFields(lang, fields);
                break;
            case RecentExposuresTopicals:
                AppendExposuresFields(lang, fields);
                break;
            case CurrentMedications:
                AppendMedicationsFields(lang, fields);
                break;
            case TrainingScheduleEquipment:
                AppendTrainingFields(lang, fields);
                break;
        }
    }

    private static void AppendSymptomOnsetFields(string lang, DateOnly today, List<IntakeFieldSpecDto> fields)
    {
        string minIso = today.AddYears(-5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string maxIso = today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "onset_date",
            TemplateId: SymptomOnset,
            Kind: IntakeFieldKind.LocalDate,
            LabelLocalized: Localize(lang, "When did the symptoms start?", "Когда начались симптомы?", "Kdy příznaky začaly?"),
            MinDateIso: minIso,
            MaxDateIso: maxIso));
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "duration_days",
            TemplateId: SymptomOnset,
            Kind: IntakeFieldKind.DecimalQuantity,
            LabelLocalized: Localize(lang, "Approximate duration (days)", "Длительность (в днях)", "Přibližné trvání (dny)"),
            CanonicalUcumUnit: "d",
            MinDecimalText: "0",
            MaxDecimalText: "3650",
            StepDecimalText: "1"));
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "symptom_course",
            TemplateId: SymptomOnset,
            Kind: IntakeFieldKind.SingleSelect,
            LabelLocalized: Localize(lang, "How have symptoms changed?", "Как меняются симптомы?", "Jak se příznaky vyvíjejí?"),
            Options:
            [
                new("sudden_acute", Localize(lang, "Sudden onset", "Острое начало", "Náhlý začátek")),
                new("gradual_worsening", Localize(lang, "Gradually worsening", "Постепенно усиливаются", "Postupně se zhoršují")),
                new("fluctuating", Localize(lang, "Comes and goes", "Волнообразно", "Kolísavý průběh")),
                new("improving", Localize(lang, "Improving", "Улучшаются", "Zlepšují se")),
            ]));
    }

    private static void AppendFeverCheckFields(string lang, List<IntakeFieldSpecDto> fields)
    {
        fields.Add(CreateTriStateField("fever_present", FeverCheck, lang,
            Localize(lang, "Fever or chills?", "Повышение температуры или озноб?", "Horečka nebo zimnice?")));
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "body_temp_cel",
            TemplateId: FeverCheck,
            Kind: IntakeFieldKind.DecimalQuantity,
            LabelLocalized: Localize(lang, "Measured temperature (°C, if taken)", "Измеренная температура (°C, если измеряли)", "Naměřená teplota (°C, pokud víte)"),
            CanonicalUcumUnit: "Cel",
            MinDecimalText: "34.0",
            MaxDecimalText: "43.0",
            StepDecimalText: "0.1"));
        fields.Add(CreateTriStateField("shortness_of_breath", FeverCheck, lang,
            Localize(lang, "Difficulty breathing or shortness of breath at rest?", "Тяжёлая одышка или затруднённое дыхание?", "Těžká dušnost nebo potíže s dýcháním?")));
        fields.Add(CreateTriStateField("lip_tongue_swelling", FeverCheck, lang,
            Localize(lang, "Swelling of lips, tongue, or throat?", "Отёк губ, языка или горла?", "Otok rtů, jazyka nebo hrdla?")));
    }

    private static void AppendPruritusPainFields(string lang, List<IntakeFieldSpecDto> fields)
    {
        fields.Add(CreateScaleField("pruritus_0_10", PruritusPain, lang,
            Localize(lang, "Itching intensity (0–10)", "Интенсивность зуда (0–10)", "Intenzita svědění (0–10)"),
            Localize(lang, "0 — No itch", "0 — Нет зуда", "0 — Bez svědění"),
            Localize(lang, "10 — Severe itch", "10 — Сильный зуд", "10 — Silné svědění")));
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "sensory_qualities",
            TemplateId: PruritusPain,
            Kind: IntakeFieldKind.MultiSelect,
            LabelLocalized: Localize(lang, "Sensory features", "Характер ощущений", "Charakter obtíží"),
            Options:
            [
                new("itching", Localize(lang, "Itching", "Зуд", "Svědění")),
                new("burning", Localize(lang, "Burning", "Жжение", "Pálení")),
                new("throbbing", Localize(lang, "Throbbing", "Пульсация", "Pulzování")),
                new("sharp", Localize(lang, "Sharp pain", "Острая боль", "Ostrá bolest")),
                new("tenderness", Localize(lang, "Tenderness to touch", "Болезненность при касании", "Citlivost na dotek")),
                new("none", Localize(lang, "None of these", "Ничего из перечисленного", "Nic z uvedeného")),
            ]));
    }

    private static void AppendExposuresFields(string lang, List<IntakeFieldSpecDto> fields)
    {
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "recent_exposures",
            TemplateId: RecentExposuresTopicals,
            Kind: IntakeFieldKind.MultiSelect,
            LabelLocalized: Localize(lang, "Recent products or exposures (last 14 days)", "Новые средства или контакты (за 14 дней)", "Nové přípravky nebo expozice (posledních 14 dní)"),
            Options:
            [
                new("topical_steroid", Localize(lang, "Topical steroid cream/ointment", "Гормональная (стероидная) мазь/крем", "Kortikoidní krém/mast")),
                new("new_cosmetic_cleanser", Localize(lang, "New skincare / cosmetic", "Новая косметика / уход", "Nová kosmetika / péče")),
                new("new_detergent", Localize(lang, "New detergent / fabric", "Новый порошок / ткань", "Nový prací prostředek")),
                new("sun_exposure", Localize(lang, "Strong sun / UV exposure", "Активное солнце / УФ", "Silné slunce / UV")),
                new("new_food_supplement", Localize(lang, "New food or supplement", "Новый продукт / добавка", "Nová potravina / doplněk")),
                new("ill_contact", Localize(lang, "Contact with infection", "Контакт с инфекцией", "Kontakt s infekcí")),
                new("none", Localize(lang, "No new exposures", "Новых контактов не было", "Žádná nová expozice")),
            ]));
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "exposure_notes",
            TemplateId: RecentExposuresTopicals,
            Kind: IntakeFieldKind.ShortText,
            LabelLocalized: Localize(lang, "Product names or brief context (optional)", "Названия средств или краткое уточнение", "Názvy přípravků nebo krátká poznámka"),
            MaxLength: 200));
    }

    private static void AppendMedicationsFields(string lang, List<IntakeFieldSpecDto> fields)
    {
        fields.Add(CreateTriStateField("taking_medications", CurrentMedications, lang,
            Localize(lang, "Currently taking medications or supplements (including Biotin)?", "Принимаете ли сейчас лекарства или добавки (включая биотин)?", "Užíváte nyní léky nebo doplňky stravy (včetně biotinu)?")));
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "medication_list_note",
            TemplateId: CurrentMedications,
            Kind: IntakeFieldKind.ShortText,
            LabelLocalized: Localize(lang, "Active medications / doses (optional)", "Принимаемые препараты и дозировки", "Užívané léky a dávkování"),
            MaxLength: 200));
    }

    private static void AppendTrainingFields(string lang, List<IntakeFieldSpecDto> fields)
    {
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "days_per_week",
            TemplateId: TrainingScheduleEquipment,
            Kind: IntakeFieldKind.SingleSelect,
            LabelLocalized: Localize(lang, "Preferred training days per week", "Тренировочных дней в неделю", "Tréninkové dny v týdnu"),
            Options:
            [
                new("days_2", Localize(lang, "2 days / week", "2 дня / нед", "2 dny / týden")),
                new("days_3", Localize(lang, "3 days / week", "3 дня / нед", "3 dny / týden")),
                new("days_4", Localize(lang, "4 days / week", "4 дня / нед", "4 dny / týden")),
                new("days_5", Localize(lang, "5 days / week", "5 дней / нед", "5 dní / týden")),
            ]));
        fields.Add(new IntakeFieldSpecDto(
            FieldId: "available_equipment",
            TemplateId: TrainingScheduleEquipment,
            Kind: IntakeFieldKind.MultiSelect,
            LabelLocalized: Localize(lang, "Available equipment", "Доступный инвентарь", "Dostupné vybavení"),
            Options:
            [
                new("bodyweight", Localize(lang, "Bodyweight only", "Собственный вес", "Vlastní váha")),
                new("dumbbells", Localize(lang, "Dumbbells", "Гантели", "Jednoručky")),
                new("barbell_rack", Localize(lang, "Barbell & rack", "Штанга и стойки", "Velká činka a stojan")),
                new("cables_machines", Localize(lang, "Cables & machines", "Тренажёры и блоки", "Kladky a stroje")),
                new("kettlebells", Localize(lang, "Kettlebells", "Гири", "Kettlebelly")),
                new("resistance_bands", Localize(lang, "Resistance bands", "Эспандеры / ленты", "Odporové gumy")),
            ]));
        fields.Add(CreateTriStateField("joint_or_spine_pain", TrainingScheduleEquipment, lang,
            Localize(lang, "Any current joint, tendon, or back pain?", "Есть ли сейчас боль в суставах, связках или спине?", "Máte nyní bolesti kloubů, šlach nebo zad?")));
    }

    private static IntakeFieldSpecDto CreateScaleField(
        string fieldId, string templateId, string lang, string label, string minLabel, string maxLabel)
    {
        _ = lang;
        return new IntakeFieldSpecDto(
            FieldId: fieldId,
            TemplateId: templateId,
            Kind: IntakeFieldKind.ScaleZeroToTen,
            LabelLocalized: label,
            MinLabelLocalized: minLabel,
            MaxLabelLocalized: maxLabel);
    }

    private static IntakeFieldSpecDto CreateTriStateField(
        string fieldId, string templateId, string lang, string label) =>
        new(
            FieldId: fieldId,
            TemplateId: templateId,
            Kind: IntakeFieldKind.TriStateBoolean,
            LabelLocalized: label,
            YesLabelLocalized: Localize(lang, "Yes", "Да", "Ano"),
            NoLabelLocalized: Localize(lang, "No", "Нет", "Ne"),
            UnsureLabelLocalized: Localize(lang, "Not sure", "Не уверен(а)", "Nevím"));

    private static string NormalizeLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return "en";
        }

        string trimmed = locale.Trim();
        if (trimmed.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
        {
            return "ru";
        }

        return trimmed.StartsWith("cs", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("cz", StringComparison.OrdinalIgnoreCase)
            ? "cs"
            : "en";
    }

    private static string Localize(string lang, string en, string ru, string cs) =>
        lang switch
        {
            "ru" => ru,
            "cs" => cs,
            _ => en,
        };
}
