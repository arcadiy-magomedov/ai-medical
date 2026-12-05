using System.Globalization;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Nutrition;

public static partial class NutritionCalculators
{
    private const string MicronutrientUlCitation =
        "National Institutes of Health Office of Dietary Supplements (NIH ODS) & NASEM Food and Nutrition Board Dietary Reference Intakes Tolerable Upper Intake Levels; EFSA Panel on Nutrition, Novel Foods and Food Allergens (NDA) Scientific Opinions on Tolerable Upper Intake Levels for Vitamin B6 (2023;21(5):e08006), Selenium (2023), Vitamin A, Vitamin D, Iron, Zinc, and Calcium; ACG 2023 Celiac Disease Guidelines.";

    /// <summary>
    /// Evaluates supplemental/dietary micronutrient intakes against age-stratified NIH ODS and EFSA Tolerable Upper Intake Levels (<c>UL</c>),
    /// acute-phase <c>Ferritin + CRP</c> masking, celiac pre-test gluten lock, and time-limited low-FODMAP reintroduction rules.
    /// </summary>
    /// <param name="input">Structured micronutrient, ferritin/CRP, celiac, and FODMAP inputs.</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> carrying <see cref="MicronutrientSafetyResult"/>.</returns>
    public static CalculationOutcome<MicronutrientSafetyResult> EvaluateMicronutrientAndSupplementSafety(MicronutrientSafetyInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Age is null)
        {
            throw new ArgumentException("MicronutrientSafetyInput.Age must not be null.", nameof(input));
        }

        IReadOnlyList<MicronutrientIntakeItem> items = input.Intakes ?? [];
        string celiacKey = GetCeliacProvenanceToken(input);
        string provenanceId = CalculationProvenance.ComputeId(
            "nutrition-micronutrient-ul-v1",
            ("ageDays", input.Age.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("cnt", items.Count.ToString(CultureInfo.InvariantCulture)),
            ("ferr", CalculationProvenance.FormatNullableDecimal(input.FerritinUgPerL)),
            ("crp", CalculationProvenance.FormatNullableDecimal(input.CrpMgPerL)),
            ("celiac", celiacKey),
            ("fodmap", input.LowFodmapRequestedOrActive ? "1" : "0"));

        var evaluated = new List<MicronutrientUlEvaluationItem>(items.Count);
        var ruleCodes = new List<string>();

        foreach (MicronutrientIntakeItem item in items)
        {
            if (!TryEvaluateSingleMicronutrientUl(input.Age.Years, item, input.IsPregnantOrPregnancyPossible, ruleCodes, out MicronutrientUlEvaluationItem? evaluatedItem, out string? err))
            {
                return CalculationOutcome.Failure<MicronutrientSafetyResult>("INVALID_MICRONUTRIENT_ITEM", err!, provenanceId, MicronutrientUlCitation);
            }

            evaluated.Add(evaluatedItem!);
        }

        bool ferritinMasked = EvaluateFerritinAndCrpRule(input, ruleCodes);
        bool celiacLock = input.SuspectedCeliacOrGlutenSensitivity && !input.CeliacSerologyCompleted;
        if (celiacLock)
        {
            ruleCodes.Add("CELIAC_PRETEST_GLUTEN_LOCK_DO_NOT_ELIMINATE_GLUTEN_BEFORE_TTG_IGA_AND_TOTAL_IGA");
        }

        bool fodmapReintro = input.LowFodmapRequestedOrActive || (input.LowFodmapWeeksElapsed is > 0);
        if (fodmapReintro)
        {
            ruleCodes.Add(input.LowFodmapWeeksElapsed is > 6
                ? "LOW_FODMAP_EXCEEDED_6_WEEKS_IMMEDIATE_SUBGROUP_REINTRODUCTION_REQUIRED"
                : "LOW_FODMAP_TIME_LIMITED_2_TO_6_WEEKS_REINTRODUCTION_REQUIRED");
        }

        bool anyBreach = evaluated.Exists(static x => x.ExceedsEfsaUpperLimit || x.ExceedsNihOdsUpperLimit);
        return CalculationOutcome.Success(
            new MicronutrientSafetyResult(evaluated, anyBreach, ferritinMasked, celiacLock, fodmapReintro, ruleCodes),
            provenanceId,
            MicronutrientUlCitation);
    }

    private static bool TryEvaluateSingleMicronutrientUl(
        int ageYears,
        MicronutrientIntakeItem item,
        bool pregnancyPossible,
        List<string> ruleCodes,
        out MicronutrientUlEvaluationItem? result,
        out string? errorMessage)
    {
        result = null;
        errorMessage = null;
        if (item is null || string.IsNullOrWhiteSpace(item.NutrientCode) || item.DailyAmount < 0m)
        {
            errorMessage = "Micronutrient NutrientCode must be non-empty and DailyAmount >= 0.";
            return false;
        }

        string code = NormalizeNutrientKey(item.NutrientCode);
        if (!TryResolveCanonicalAmountAndUls(ageYears, code, item.DailyAmount, item.Unit, out decimal amount, out string unit, out decimal nihUl, out decimal efsaUl))
        {
            errorMessage = $"Unsupported nutrient '{item.NutrientCode}' or unit '{item.Unit}'.";
            return false;
        }

        bool exceedsEfsa = amount > efsaUl;
        bool exceedsNih = amount > nihUl;
        string? warning = BuildMicronutrientClinicalWarning(code, amount, efsaUl, nihUl, item.IsPhysicianPrescribedTherapeuticRepletion, pregnancyPossible, ruleCodes);
        result = new MicronutrientUlEvaluationItem(code, amount, unit, nihUl, efsaUl, exceedsEfsa, exceedsNih, warning);
        return true;
    }

    private static string GetCeliacProvenanceToken(MicronutrientSafetyInput input)
    {
        if (!input.SuspectedCeliacOrGlutenSensitivity)
        {
            return "0";
        }

        return input.CeliacSerologyCompleted ? "done" : "pretest";
    }

    private static string NormalizeNutrientKey(string raw)
    {
        string token = raw.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');
        return token switch
        {
            "VIT_A" or "VITAMIN_A" or "RETINOL" => "vitamin_a",
            "VIT_D" or "VITAMIN_D" or "VITAMIN_D3" or "CHOLECALCIFEROL" => "vitamin_d",
            "VIT_B6" or "VITAMIN_B6" or "B6" or "PYRIDOXINE" => "vitamin_b6",
            "IRON" or "FE" or "ELEMENTAL_IRON" => "iron",
            "ZINC" or "ZN" => "zinc",
            "SELENIUM" or "SE" => "selenium",
            "CALCIUM" or "CA" => "calcium",
            _ => token,
        };
    }

    private static bool TryResolveCanonicalAmountAndUls(
        int ageYears,
        string code,
        decimal rawAmount,
        string rawUnit,
        out decimal canonicalAmount,
        out string canonicalUnit,
        out decimal nihUl,
        out decimal efsaUl)
    {
        canonicalAmount = 0m;
        canonicalUnit = string.Empty;
        nihUl = 0m;
        efsaUl = 0m;
        string unit = (rawUnit ?? string.Empty).Trim().ToUpperInvariant();

        switch (code)
        {
            case "vitamin_a":
                if (!TryConvertRetinolOrVitDToUg(rawAmount, unit, iuFactorUg: 0.3m, out canonicalAmount))
                {
                    return false;
                }

                canonicalUnit = "ug";
                (nihUl, efsaUl) = GetVitaminAUlsUg(ageYears);
                return true;
            case "vitamin_d":
                if (!TryConvertRetinolOrVitDToUg(rawAmount, unit, iuFactorUg: 0.025m, out canonicalAmount))
                {
                    return false;
                }

                canonicalUnit = "ug";
                (nihUl, efsaUl) = GetVitaminDUlsUg(ageYears);
                return true;
            case "selenium":
                if (!TryConvertMassToUg(rawAmount, unit, out canonicalAmount))
                {
                    return false;
                }

                canonicalUnit = "ug";
                (nihUl, efsaUl) = GetSeleniumUlsUg(ageYears);
                return true;
            case "vitamin_b6":
            case "iron":
            case "zinc":
            case "calcium":
                if (!TryConvertMassToMg(rawAmount, unit, out canonicalAmount))
                {
                    return false;
                }

                canonicalUnit = "mg";
                (nihUl, efsaUl) = GetMilligramNutrientUls(code, ageYears);
                return true;
            default:
                return false;
        }
    }

    private static bool TryConvertRetinolOrVitDToUg(decimal val, string unit, decimal iuFactorUg, out decimal ug)
    {
        if (unit is "IU" or "[IU]")
        {
            ug = DecimalMath.Round(val * iuFactorUg, 2);
            return true;
        }

        return TryConvertMassToUg(val, unit, out ug);
    }

    private static bool TryConvertMassToUg(decimal val, string unit, out decimal ug)
    {
        if (unit is "UG" or "MCG" or "ΜG" or "МКГ")
        {
            ug = DecimalMath.Round(val, 2);
            return true;
        }

        if (unit is "MG" or "МГ")
        {
            ug = DecimalMath.Round(val * 1000m, 2);
            return true;
        }

        ug = 0m;
        return false;
    }

    private static bool TryConvertMassToMg(decimal val, string unit, out decimal mg)
    {
        if (unit is "MG" or "МГ")
        {
            mg = DecimalMath.Round(val, 2);
            return true;
        }

        if (unit is "G" or "Г")
        {
            mg = DecimalMath.Round(val * 1000m, 2);
            return true;
        }

        if (unit is "UG" or "MCG" or "ΜG" or "МКГ")
        {
            mg = DecimalMath.Round(val / 1000m, 4);
            return true;
        }

        mg = 0m;
        return false;
    }

    private static (decimal NihUg, decimal EfsaUg) GetVitaminAUlsUg(int ageYears) =>
        ageYears switch
        {
            <= 3 => (600m, 800m),
            <= 8 => (900m, 1100m),
            <= 13 => (1700m, 1500m),
            < 18 => (2800m, 2000m),
            _ => (3000m, 3000m),
        };

    private static (decimal NihUg, decimal EfsaUg) GetVitaminDUlsUg(int ageYears) =>
        ageYears switch
        {
            < 1 => (37.5m, 25m),
            <= 3 => (62.5m, 50m),
            <= 8 => (75m, 50m),
            <= 10 => (100m, 50m),
            _ => (100m, 100m),
        };

    private static (decimal NihUg, decimal EfsaUg) GetSeleniumUlsUg(int ageYears) =>
        ageYears switch
        {
            <= 3 => (90m, 70m),
            <= 8 => (150m, 95m),
            <= 13 => (280m, 160m),
            < 18 => (400m, 230m),
            _ => (400m, 255m),
        };

    private static (decimal NihMg, decimal EfsaMg) GetMilligramNutrientUls(string code, int ageYears) =>
        code switch
        {
            "vitamin_b6" => ageYears switch
            {
                <= 3 => (30m, 2.2m),
                <= 8 => (40m, 3.8m),
                <= 13 => (60m, 6.1m),
                < 18 => (80m, 8.6m),
                _ => (100m, 12m),
            },
            "iron" => ageYears < 14 ? (40m, 40m) : (45m, 40m),
            "zinc" => ageYears switch
            {
                <= 3 => (7m, 7m),
                <= 8 => (12m, 10m),
                <= 13 => (23m, 18m),
                < 18 => (34m, 22m),
                _ => (40m, 25m),
            },
            _ => ageYears switch
            {
                <= 8 => (2500m, 2500m),
                < 18 => (3000m, 2500m),
                <= 50 => (2500m, 2500m),
                _ => (2000m, 2500m),
            },
        };

    private static string? BuildMicronutrientClinicalWarning(
        string code,
        decimal amount,
        decimal efsaUl,
        decimal nihUl,
        bool prescribedTherapeutic,
        bool pregnancyPossible,
        List<string> ruleCodes)
    {
        if (string.Equals(code, "vitamin_b6", StringComparison.Ordinal) && amount > efsaUl)
        {
            ruleCodes.Add(amount > nihUl ? "VITAMIN_B6_EXCEEDS_NIH_100MG_AND_EFSA_12MG_NEUROPATHY_RISK" : "VITAMIN_B6_EXCEEDS_EFSA_12MG_SENSORY_NEUROPATHY_WARNING");
            return $"Pyridoxine {amount.ToString(CultureInfo.InvariantCulture)} mg/d exceeds EFSA UL ({efsaUl.ToString(CultureInfo.InvariantCulture)} mg/d; US NIH UL {nihUl.ToString(CultureInfo.InvariantCulture)} mg/d): chronic excess causes sensory peripheral neuropathy.";
        }

        if (string.Equals(code, "zinc", StringComparison.Ordinal) && amount > efsaUl)
        {
            ruleCodes.Add(amount > nihUl ? "ZINC_EXCEEDS_NIH_40MG_COPPER_DEPLETION_RISK" : "ZINC_EXCEEDS_EFSA_25MG_COPPER_DEPLETION_WARNING");
            return $"Zinc {amount.ToString(CultureInfo.InvariantCulture)} mg/d exceeds UL (EFSA {efsaUl.ToString(CultureInfo.InvariantCulture)} mg/d, NIH {nihUl.ToString(CultureInfo.InvariantCulture)} mg/d): prolonged high zinc induces intestinal metallothionein and secondary copper deficiency/anemia.";
        }

        if (string.Equals(code, "vitamin_a", StringComparison.Ordinal) && (amount > efsaUl || (pregnancyPossible && amount >= 3000m)))
        {
            ruleCodes.Add("VITAMIN_A_RETINOL_UL_HEPATOTOXICITY_AND_TERATOGENICITY_WARNING");
            return "Preformed Vitamin A retinol exceeds UL: risk of hepatotoxicity and teratogenicity in pregnancy.";
        }

        if (string.Equals(code, "iron", StringComparison.Ordinal) && amount > nihUl)
        {
            ruleCodes.Add(prescribedTherapeutic ? "IRON_ABOVE_PREVENTIVE_UL_PHYSICIAN_THERAPY_NOTED" : "IRON_UNMONITORED_UL_BREACH_GI_AND_OVERLOAD_RISK");
            return prescribedTherapeutic
                ? "Elemental iron exceeds preventive 45 mg/d UL under physician-prescribed repletion; monitor ferritin/CBC and GI tolerance."
                : "Unmonitored elemental iron exceeds 45 mg/d UL: risk of GI mucosal injury and iron overload (hemochromatosis).";
        }

        if (amount > efsaUl || amount > nihUl)
        {
            ruleCodes.Add($"{code.ToUpperInvariant()}_UPPER_LIMIT_EXCEEDED");
            return $"{code} intake exceeds tolerable upper limit (EFSA {efsaUl.ToString(CultureInfo.InvariantCulture)}, NIH {nihUl.ToString(CultureInfo.InvariantCulture)}).";
        }

        return null;
    }

    private static bool EvaluateFerritinAndCrpRule(MicronutrientSafetyInput input, List<string> ruleCodes)
    {
        if (!input.FerritinUgPerL.HasValue)
        {
            return false;
        }

        if (input.CrpMgPerL is > 5.0m && input.FerritinUgPerL.Value < 100m)
        {
            ruleCodes.Add("FERRITIN_MASKED_BY_ACUTE_PHASE_CRP_CHECK_TSAT_AND_STFR");
            return true;
        }

        decimal lowCutoff = input.Age.IsPediatric ? 15m : 30m;
        if (input.FerritinUgPerL.Value < lowCutoff)
        {
            ruleCodes.Add("LOW_FERRITIN_ABSOLUTE_IRON_DEPLETION");
        }

        return false;
    }
}
