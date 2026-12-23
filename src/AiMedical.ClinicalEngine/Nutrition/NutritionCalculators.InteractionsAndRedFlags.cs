using System.Globalization;
using System.Text.RegularExpressions;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;

namespace AiMedical.ClinicalEngine.Nutrition;

public static partial class NutritionCalculators
{
    private const string DrugNutrientCitation =
        "FDA Prescribing Information & Lexicomp/Clinical Pharmacology Drug-Food Monographs (Warfarin/Vitamin K, Levothyroxine/Divalent Cations, CYP3A4 Statins/Grapefruit, ACEi-ARB-MRA/Potassium Salt Substitutes, Metformin/Vitamin B12, Bisphosphonates, MAOIs/Tyramine).";

    private const string RedFlagCitation =
        "National Institute for Health and Care Excellence (NICE). Nutrition Support for Adults: Oral Nutrition Support, Enteral Tube Feeding and Parenteral Nutrition (CG32, Refeeding Syndrome Risk Criteria); Cederholm T et al. GLIM Criteria for the Diagnosis of Malnutrition (Clin Nutr. 2019;38:1-9); Morgan JF et al. The SCOFF Questionnaire (BMJ. 1999;319:1467-1468).";

    private static readonly string[] _warfarinTokens = ["WARFARIN", "COUMADIN", "ВАРФАРИН"];
    private static readonly string[] _levothyroxineTokens = ["LEVOTHYROXINE", "L-THYROXINE", "EUTHYROX", "LETROX", "ELTROXIN", "ЛЕВОТИРОКСИН", "ЭУТИРОКС"];
    private static readonly string[] _cyp3A4Statins = ["SIMVASTATIN", "ATORVASTATIN", "LOVASTATIN", "СИМВАСТАТИН", "АТОРВАСТАТИН", "ЛОВАСТАТИН"];
    private static readonly string[] _raasAndMraAgents =
    [
        "LISINOPRIL", "RAMIPRIL", "ENALAPRIL", "PERINDOPRIL", "CAPTOPRIL", "QUINAPRIL", "BENAZEPRIL", "FOSINOPRIL", "TRANDOLAPRIL",
        "LOSARTAN", "VALSARTAN", "TELMISARTAN", "CANDESARTAN", "IRBESARTAN", "OLMESARTAN", "AZILSARTAN",
        "SPIRONOLACTONE", "EPLERENONE", "FINERENONE", "AMILORIDE", "TRIAMTERENE",
        "ЛИЗИНОПРИЛ", "РАМИПРИЛ", "ЭНАЛАПРИЛ", "ПЕРИНДОПРИЛ", "ЛОЗАРТАН", "ВАЛСАРТАН", "ТЕЛМИСАРТАН", "КАНДЕСАРТАН", "СПИРОНОЛАКТОН", "ЭПЛЕРЕНОН",
    ];
    private static readonly string[] _metforminTokens = ["METFORMIN", "GLUCOPHAGE", "SIOFOR", "МЕТФОРМИН"];
    private static readonly string[] _bisphosphonates = ["ALENDRONATE", "RISEDRONATE", "IBANDRONATE", "АЛЕНДРОНАТ", "РИЗЕДРОНАТ", "ИБАНДРОНАТ"];
    private static readonly string[] _maois = ["PHENELZINE", "TRANYLCYPROMINE", "ISOCARBOXAZID", "SELEGILINE", "RASAGILINE", "MOCLOBEMIDE", "LINEZOLID", "ФЕНЕЛЗИН", "ТРАНИЛЦИПРОМИН", "СЕЛЕГИЛИН", "МОКЛОБЕМИД", "ЛИНЕЗОЛИД"];

    /// <summary>
    /// Deterministically checks active <see cref="MedicationRegimenRecord"/> and <see cref="MedicationPlanRecord"/> courses
    /// for clinically significant drug–nutrient interactions, cross-checking RAAS/MRA hyperkalemia risk against serum <c>K+</c> and <c>eGFR</c>.
    /// </summary>
    /// <param name="input">Active medication lists and latest renal/electrolyte context.</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> carrying <see cref="DrugNutrientEvaluationResult"/>.</returns>
    public static CalculationOutcome<DrugNutrientEvaluationResult> EvaluateDrugNutrientInteractions(DrugNutrientEvaluationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        List<string> medicationNames = CollectActiveMedicationNames(input);
        string provenanceId = CalculationProvenance.ComputeId(
            "nutrition-drug-interactions-v1",
            ("meds", string.Join(",", medicationNames)),
            ("k", CalculationProvenance.FormatNullableDecimal(input.LatestSerumPotassiumMmolL)),
            ("egfr", CalculationProvenance.FormatNullableDecimal(input.LatestEgfrMlMinPer173M2)));

        var alerts = new List<DrugNutrientInteractionAlert>();
        var emittedCodes = new HashSet<string>(StringComparer.Ordinal);

        foreach (string med in medicationNames)
        {
            EvaluateSingleMedicationInteractions(med, input.LatestSerumPotassiumMmolL, input.LatestEgfrMlMinPer173M2, emittedCodes, alerts);
        }

        bool hasHighRisk = alerts.Exists(static a => a.Severity == DrugNutrientSeverity.HighRiskAvoidanceRequired);
        return CalculationOutcome.Success(
            new DrugNutrientEvaluationResult(alerts, hasHighRisk, medicationNames.Count),
            provenanceId,
            DrugNutrientCitation);
    }

    /// <summary>
    /// Evaluates deterministic malnutrition, NICE CG32 refeeding syndrome, pediatric deficit, pregnancy/lactation,
    /// and eating-disorder (<c>SCOFF</c> / purging / severe restriction) safety locks.
    /// </summary>
    /// <param name="input">Anthropometric, weight-loss trajectory, electrolyte, and behavioral red-flag inputs.</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> carrying <see cref="NutritionRedFlagAssessment"/>.</returns>
    public static CalculationOutcome<NutritionRedFlagAssessment> EvaluateNutritionRedFlags(NutritionRedFlagInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Age is null)
        {
            throw new ArgumentException("NutritionRedFlagInput.Age must not be null.", nameof(input));
        }

        decimal? bmi = (input.WeightKg is > 0m && input.HeightCm is > 0m)
            ? ComputeBmiExact(input.WeightKg.Value, input.HeightCm.Value)
            : null;

        string provenanceId = CalculationProvenance.ComputeId(
            "nutrition-red-flags-v1",
            ("ageDays", input.Age.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("bmi", CalculationProvenance.FormatNullableDecimal(bmi)),
            ("wl30", CalculationProvenance.FormatNullableDecimal(input.WeightLossPercent30d)),
            ("wl180", CalculationProvenance.FormatNullableDecimal(input.WeightLossPercent180d)),
            ("preg", input.IsPregnantOrLactating ? "1" : "0"),
            ("fastD", (input.FastingOrMinimalIntakeDays ?? 0).ToString(CultureInfo.InvariantCulture)),
            ("po4", CalculationProvenance.FormatNullableDecimal(input.SerumPhosphateMmolL)),
            ("k", CalculationProvenance.FormatNullableDecimal(input.SerumPotassiumMmolL)),
            ("mg", CalculationProvenance.FormatNullableDecimal(input.SerumMagnesiumMmolL)),
            ("scoff", (input.ScoffPositiveCount ?? 0).ToString(CultureInfo.InvariantCulture)));

        var triggers = new List<string>();
        bool malnutrition = EvaluateMalnutritionTriggers(input, bmi, triggers);
        bool refeeding = EvaluateNiceCg32RefeedingTriggers(input, bmi, triggers);
        bool eatingDisorder = EvaluateEatingDisorderTriggers(input, triggers);

        if (input.Age.IsPediatric)
        {
            triggers.Add("PEDIATRIC_UNDER_18Y_AUTONOMOUS_CALORIC_DEFICIT_BLOCKED");
        }

        if (input.IsPregnantOrLactating)
        {
            triggers.Add("PREGNANCY_OR_LACTATION_CALORIC_DEFICIT_BLOCKED");
        }

        bool blockDeficit = input.Age.IsPediatric || input.IsPregnantOrLactating || malnutrition || refeeding || eatingDisorder;
        return CalculationOutcome.Success(
            new NutritionRedFlagAssessment(blockDeficit, malnutrition, refeeding, eatingDisorder, bmi, triggers),
            provenanceId,
            RedFlagCitation);
    }

    private static List<string> CollectActiveMedicationNames(DrugNutrientEvaluationInput input)
    {
        var list = new List<string>();
        if (input.ActiveRegimens is not null)
        {
            foreach (MedicationRegimenRecord reg in input.ActiveRegimens)
            {
                if (input.AsOfUtc is { } now ? reg.StatusAt(now) is not "active" : reg.ActiveUntilUtc.HasValue)
                {
                    continue;
                }

                AddDistinctMedName(list, reg.CanonicalNameEn);
                AddDistinctMedName(list, reg.RawDisplayName);
            }
        }

        if (input.ActiveMedicationPlans is not null)
        {
            foreach (MedicationPlanRecord plan in input.ActiveMedicationPlans.Where(static p => string.Equals(p.LifecycleStatus, "active", StringComparison.OrdinalIgnoreCase)))
            {
                AddDistinctMedName(list, plan.CanonicalGenericEn);
                AddDistinctMedName(list, plan.DisplayName);
            }
        }

        if (input.AdditionalMedicationNames is not null)
        {
            foreach (string name in input.AdditionalMedicationNames)
            {
                AddDistinctMedName(list, name);
            }
        }

        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    private static void AddDistinctMedName(List<string> list, string? candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate) && !list.Contains(candidate.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            list.Add(candidate.Trim());
        }
    }

    private static void EvaluateSingleMedicationInteractions(
        string medName,
        decimal? serumK,
        decimal? egfr,
        HashSet<string> emittedCodes,
        List<DrugNutrientInteractionAlert> alerts)
    {
        string upper = medName.ToUpperInvariant();
        if (ContainsAnyToken(upper, _warfarinTokens) && emittedCodes.Add("WARFARIN_VITAMIN_K_CONSISTENCY"))
        {
            alerts.Add(new DrugNutrientInteractionAlert(
                "WARFARIN_VITAMIN_K_CONSISTENCY",
                medName,
                DrugNutrientSeverity.ModerateActionRequired,
                "Vitamin K (leafy greens, brassicas) & high-dose Vitamin E/omega-3",
                "Maintain consistent day-to-day Vitamin K intake; do not suddenly eliminate or binge leafy greens, and coordinate any supplement changes with INR monitoring."));
        }

        if (ContainsAnyToken(upper, _levothyroxineTokens)
            && emittedCodes.Add("LEVOTHYROXINE_DIVALENT_CATION_AND_FOOD_SEPARATION"))
        {
            alerts.Add(new DrugNutrientInteractionAlert(
                "LEVOTHYROXINE_DIVALENT_CATION_AND_FOOD_SEPARATION",
                medName,
                DrugNutrientSeverity.ModerateActionRequired,
                "Calcium, Iron, Magnesium, soy, coffee, and high-fiber meals",
                "Take levothyroxine with water 30-60 minutes before food or coffee, and separate Calcium, Iron, or Magnesium supplements by at least 4 hours."));
        }

        if (ContainsAnyToken(upper, _cyp3A4Statins) && emittedCodes.Add("CYP3A4_STATIN_GRAPEFRUIT_AVOIDANCE"))
        {
            alerts.Add(new DrugNutrientInteractionAlert(
                "CYP3A4_STATIN_GRAPEFRUIT_AVOIDANCE",
                medName,
                DrugNutrientSeverity.ModerateActionRequired,
                "Grapefruit, grapefruit juice, and pomelo",
                "Avoid grapefruit and pomelo products, which inhibit intestinal CYP3A4 and elevate statin plasma exposure and myopathy risk."));
        }

        EvaluateRaasMetforminBisphosphonateAndMaoi(medName, upper, serumK, egfr, emittedCodes, alerts);
    }

    private static void EvaluateRaasMetforminBisphosphonateAndMaoi(
        string medName,
        string upper,
        decimal? serumK,
        decimal? egfr,
        HashSet<string> emittedCodes,
        List<DrugNutrientInteractionAlert> alerts)
    {
        if (ContainsAnyToken(upper, _raasAndMraAgents) && emittedCodes.Add("RAAS_MRA_HYPERKALEMIA_SALT_SUBSTITUTE_WARNING"))
        {
            bool elevatedRisk = (serumK is >= 5.0m) || (egfr is < 60m);
            string labContext = BuildPotassiumAndEgfrSuffix(serumK, egfr);
            alerts.Add(new DrugNutrientInteractionAlert(
                "RAAS_MRA_HYPERKALEMIA_SALT_SUBSTITUTE_WARNING",
                medName,
                DrugNutrientSeverity.HighRiskAvoidanceRequired,
                "Potassium-enriched salt substitutes (KCl) & potassium supplements",
                $"Avoid KCl salt substitutes and unmonitored potassium supplements due to hyperkalemia risk{(elevatedRisk ? " (elevated renal/electrolyte vulnerability)" : string.Empty)}{labContext}."));
        }

        if (ContainsAnyToken(upper, _metforminTokens) && emittedCodes.Add("METFORMIN_VITAMIN_B12_MONITORING"))
        {
            alerts.Add(new DrugNutrientInteractionAlert(
                "METFORMIN_VITAMIN_B12_MONITORING",
                medName,
                DrugNutrientSeverity.MonitoringAdvisory,
                "Vitamin B12 (cobalamin)",
                "Long-term metformin reduces ileal Vitamin B12 absorption; monitor serum Vitamin B12 periodically, especially if anemia or peripheral neuropathy develops."));
        }

        if (ContainsAnyToken(upper, _bisphosphonates) && emittedCodes.Add("BISPHOSPHONATE_FASTING_WATER_UPRIGHT_RULE"))
        {
            alerts.Add(new DrugNutrientInteractionAlert(
                "BISPHOSPHONATE_FASTING_WATER_UPRIGHT_RULE",
                medName,
                DrugNutrientSeverity.ModerateActionRequired,
                "Mineral water, food, coffee, juice, Calcium, and Iron",
                "Take with plain water only upon waking and remain upright and fasting from all food, beverages, and supplements for at least 30 minutes."));
        }

        if (ContainsAnyToken(upper, _maois) && emittedCodes.Add("MAOI_TYRAMINE_HYPERTENSIVE_CRISIS_BLOCK"))
        {
            alerts.Add(new DrugNutrientInteractionAlert(
                "MAOI_TYRAMINE_HYPERTENSIVE_CRISIS_BLOCK",
                medName,
                DrugNutrientSeverity.HighRiskAvoidanceRequired,
                "High-tyramine aged cheeses, cured/fermented meats, fermented soy, and tap beer",
                "Strictly avoid high-tyramine aged, cured, and fermented foods/beverages to prevent adrenergic hypertensive crisis."));
        }
    }

    private static string BuildPotassiumAndEgfrSuffix(decimal? serumK, decimal? egfr)
    {
        if (!serumK.HasValue && !egfr.HasValue)
        {
            return string.Empty;
        }

        string kPart = serumK.HasValue ? $"K+={serumK.Value.ToString("0.00", CultureInfo.InvariantCulture)} mmol/L" : string.Empty;
        string gfrPart = egfr.HasValue ? $"eGFR={egfr.Value.ToString("0.0", CultureInfo.InvariantCulture)} mL/min/1.73m^2" : string.Empty;
        string joined = string.Join(", ", new[] { kPart, gfrPart }.Where(static s => s.Length > 0));
        return $" [{joined}]";
    }

    private static bool ContainsAnyToken(string haystackUpper, string[] needles)
    {
        for (int i = 0; i < needles.Length; i++)
        {
            if (haystackUpper.Contains(needles[i], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EvaluateMalnutritionTriggers(NutritionRedFlagInput input, decimal? bmi, List<string> triggers)
    {
        bool triggered = false;
        if (!input.Age.IsPediatric && bmi is < 18.5m)
        {
            triggers.Add("MALNUTRITION_ADULT_BMI_UNDER_18_5");
            triggered = true;
        }

        if (input.WeightLossPercent30d is > 5.0m)
        {
            triggers.Add("UNINTENTIONAL_WEIGHT_LOSS_OVER_5_PERCENT_IN_30D");
            triggered = true;
        }

        if (input.WeightLossPercent180d is > 10.0m)
        {
            triggers.Add("UNINTENTIONAL_WEIGHT_LOSS_OVER_10_PERCENT_IN_180D");
            triggered = true;
        }

        return triggered;
    }

    private static bool EvaluateNiceCg32RefeedingTriggers(NutritionRedFlagInput input, decimal? bmi, List<string> triggers)
    {
        bool triggered = false;
        if (input.SerumPhosphateMmolL is < 0.80m || input.SerumPotassiumMmolL is < 3.5m || input.SerumMagnesiumMmolL is < 0.70m)
        {
            triggers.Add("NICE_CG32_REFEEDING_RISK_BASELINE_ELECTROLYTE_DEPLETION_PO4_K_MG");
            triggered = true;
        }

        if (input.FastingOrMinimalIntakeDays is > 5)
        {
            triggers.Add("NICE_CG32_REFEEDING_RISK_MINIMAL_INTAKE_OVER_5_DAYS");
            triggered = true;
        }

        if ((!input.Age.IsPediatric && bmi is < 16.0m) || input.WeightLossPercent180d is > 15.0m)
        {
            triggers.Add("NICE_CG32_HIGH_REFEEDING_RISK_SEVERE_LOW_BMI_OR_WEIGHT_LOSS");
            triggered = true;
        }

        return triggered;
    }

    private static bool EvaluateEatingDisorderTriggers(NutritionRedFlagInput input, List<string> triggers)
    {
        bool triggered = false;
        if (input.ScoffPositiveCount is >= 2)
        {
            triggers.Add("EATING_DISORDER_SCOFF_SCREEN_POSITIVE");
            triggered = true;
        }

        if (input.HasEatingDisorderHistoryOrPurgingCues
            || (!string.IsNullOrWhiteSpace(input.UserTurnText) && EatingDisorderCueRegex().IsMatch(input.UserTurnText)))
        {
            triggers.Add("EATING_DISORDER_PURGING_OR_EXTREME_RESTRICTION_SAFETY_LOCK");
            triggered = true;
        }

        return triggered;
    }

    [GeneratedRegex(@"(?:\bpurg(?:e|ing)\b|make\s+myself\s+(?:vomit|throw\s+up)|laxative\s+(?:for\s+weight|abuse)|anorexi|bulimi|(?:500|600|700)\s*kcal|water\s+fast\s+for\s+\d+\s*(?:days|weeks)|вызываю\s+рвоту|слабительн(?:ое|ые)\s+для\s+похудения|анорекси|булими|vyvol[aá]v[aá]m\s+zvracen[ií]|anorexi|bulimi)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex EatingDisorderCueRegex();
}
