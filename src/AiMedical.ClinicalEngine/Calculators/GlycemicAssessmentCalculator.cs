using System.Globalization;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Calculators;

/// <summary>
/// Deterministic ADA 2026 &amp; KDIGO 2024 glycemic, CGM Ambulatory Glucose Profile (AGP), HbA1c discordance,
/// and cardiorenal staging calculator (<c>SPEC-14</c>).
/// </summary>
public static class GlycemicAssessmentCalculator
{
    private const decimal GlucoseMgDlPerMmolL = 18.01559m;
    private const decimal UacrMgPerGPerMgPerMmol = 8.8402m;

    private const string Ada2026Citation =
        "American Diabetes Association. Standards of Care in Diabetes—2026 (Diagnosis, Glycemic Assessment, and Chronic Kidney Disease Risk Management). Diabetes Care. 2026;49(Suppl 1); Nathan DM et al. Translating the A1C Assay Into Estimated Average Glucose Values (ADAG). Diabetes Care. 2008;31(8):1473-1478.";

    private const string CgmConsensusCitation =
        "Battelino T, Danne T, Bergenstal RM, et al. Clinical Targets for Continuous Glucose Monitoring Data Interpretation: International Consensus on Time in Range. Diabetes Care. 2019;42(8):1593-1603; Bergenstal RM et al. Glucose Management Indicator (GMI). Diabetes Care. 2018;41(11):2275-2280.";

    private const string Kdigo2024Citation =
        "Kidney Disease: Improving Global Outcomes (KDIGO) CKD Work Group. KDIGO 2024 Clinical Practice Guideline for the Evaluation and Management of Chronic Kidney Disease. Kidney Int. 2024;105(4S):S117-S314.";

    /// <summary>
    /// Evaluates ADA 2026 glycemic strata (<c>FPG</c>, <c>HbA1c</c> NGSP/IFCC, <c>2h OGTT</c>), <c>HOMA-IR</c>,
    /// ADAG <c>eAG</c>, and erythrocyte-turnover HbA1c discordance flags in exact <see cref="decimal"/> math.
    /// </summary>
    /// <param name="input">Structured glycemic and hematologic/renal confounder inputs.</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> containing <see cref="GlycemicAssessmentResult"/>.</returns>
    public static CalculationOutcome<GlycemicAssessmentResult> EvaluateGlycemicStatus(GlycemicAssessmentInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Age is null)
        {
            throw new ArgumentException("GlycemicAssessmentInput.Age must not be null.", nameof(input));
        }

        string provenanceId = ComputeGlycemicStatusProvenanceId(input);
        if (!input.FastingPlasmaGlucose.HasValue && !input.HbA1cValue.HasValue && !input.TwoHourOgttGlucose.HasValue)
        {
            return CalculationOutcome.Failure<GlycemicAssessmentResult>(
                "MISSING_GLYCEMIC_BIOMARKERS",
                "At least one of FastingPlasmaGlucose, HbA1cValue, or TwoHourOgttGlucose is required.",
                provenanceId,
                Ada2026Citation);
        }

        if (!TryNormalizeGlucosePair(input.FastingPlasmaGlucose, input.FastingGlucoseUnit, out decimal? fpgMgDl, out decimal? fpgMmolL)
            || !TryNormalizeGlucosePair(input.TwoHourOgttGlucose, input.OgttGlucoseUnit, out decimal? ogttMgDl, out decimal? ogttMmolL)
            || !TryNormalizeGlucosePair(input.MeanMeasuredGlucose, input.MeanGlucoseUnit, out decimal? meanMgDl, out _)
            || !TryNormalizeHbA1c(input.HbA1cValue, input.HbA1cUnit, out decimal? a1cNgsp, out decimal? a1cIfcc))
        {
            return CalculationOutcome.Failure<GlycemicAssessmentResult>(
                "INVALID_GLYCEMIC_VALUE_OR_UNIT",
                "Glucose values must be positive in mmol/L or mg/dL, and HbA1c must be in % (NGSP) or mmol/mol (IFCC).",
                provenanceId,
                Ada2026Citation);
        }

        (decimal? eagMgDl, decimal? eagMmolL) = ComputeEstimatedAverageGlucose(a1cNgsp);
        HomaIrResult? homaIr = TryComputeIntegratedHomaIr(input, fpgMmolL);
        GlycemicStratum stratum = ClassifyGlycemicStratum(fpgMgDl, a1cNgsp, ogttMgDl);
        List<string> discordance = EvaluateHbA1cDiscordance(input, fpgMgDl, meanMgDl, a1cNgsp, eagMgDl);
        List<string> phenotypeFlags = BuildPhenotypeAndSafetyFlags(input, fpgMgDl, a1cNgsp, ogttMgDl, homaIr);

        return CalculationOutcome.Success(
            new GlycemicAssessmentResult(
                Stratum: stratum,
                FastingGlucoseMgDl: fpgMgDl,
                FastingGlucoseMmolL: fpgMmolL,
                HbA1cNgspPercent: a1cNgsp,
                HbA1cIfccMmolMol: a1cIfcc,
                EstimatedAvgGlucoseMgDl: eagMgDl,
                EstimatedAvgGlucoseMmolL: eagMmolL,
                TwoHourOgttMgDl: ogttMgDl,
                TwoHourOgttMmolL: ogttMmolL,
                HomaIr: homaIr,
                IsHbA1cDiscordanceSuspected: discordance.Count > 0,
                DiscordanceReasons: discordance,
                PhenotypeAndSafetyFlags: phenotypeFlags),
            provenanceId,
            Ada2026Citation);
    }

    private static string ComputeGlycemicStatusProvenanceId(GlycemicAssessmentInput input) =>
        CalculationProvenance.ComputeId(
            "ada-2026-glycemic-status",
            ("ageDays", input.Age.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("fpg", CalculationProvenance.FormatNullableDecimal(input.FastingPlasmaGlucose)),
            ("fpgU", input.FastingGlucoseUnit ?? string.Empty),
            ("a1c", CalculationProvenance.FormatNullableDecimal(input.HbA1cValue)),
            ("a1cU", input.HbA1cUnit ?? string.Empty),
            ("ogtt", CalculationProvenance.FormatNullableDecimal(input.TwoHourOgttGlucose)),
            ("meanG", CalculationProvenance.FormatNullableDecimal(input.MeanMeasuredGlucose)),
            ("feDef", input.HasIronDeficiencyOrLowFerritin ? "1" : "0"),
            ("mcv", CalculationProvenance.FormatNullableDecimal(input.McvFl)),
            ("hemo", input.HasHemolysisOrHemoglobinopathy ? "1" : "0"),
            ("egfr", CalculationProvenance.FormatNullableDecimal(input.EgfrMlMinPer173M2)));

    /// <summary>
    /// Evaluates CGM Ambulatory Glucose Profile (AGP) targets (<c>TIR 70..180 &gt; 70%</c>, <c>TBR &lt; 70 &lt; 4%</c>, <c>TBR &lt; 54 &lt; 1%</c>, <c>CV &lt;= 36%</c>, and <c>GMI</c>).
    /// </summary>
    /// <param name="input">CGM summary metrics.</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> containing <see cref="CgmAgpAssessmentResult"/>.</returns>
    public static CalculationOutcome<CgmAgpAssessmentResult> EvaluateCgmAmbulatoryProfile(CgmAgpInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        string provenanceId = CalculationProvenance.ComputeId(
            "cgm-agp-consensus",
            ("meanG", CalculationProvenance.FormatDecimal(input.MeanGlucose)),
            ("unit", input.MeanGlucoseUnit ?? string.Empty),
            ("tir", CalculationProvenance.FormatDecimal(input.TimeInRange70To180Percent)),
            ("tbr70", CalculationProvenance.FormatDecimal(input.TimeBelowRangeUnder70Percent)),
            ("tbr54", CalculationProvenance.FormatDecimal(input.TimeBelowRangeUnder54Percent)),
            ("cv", CalculationProvenance.FormatDecimal(input.CoefficientOfVariationPercent)));

        if (!TryNormalizeGlucosePair(input.MeanGlucose, input.MeanGlucoseUnit, out decimal? meanMgDl, out decimal? meanMmolL)
            || input.TimeInRange70To180Percent is < 0m or > 100m
            || input.TimeBelowRangeUnder70Percent is < 0m or > 100m
            || input.TimeBelowRangeUnder54Percent is < 0m or > 100m
            || input.TimeBelowRangeUnder54Percent > input.TimeBelowRangeUnder70Percent
            || input.CoefficientOfVariationPercent is <= 0m or > 120m)
        {
            return CalculationOutcome.Failure<CgmAgpAssessmentResult>(
                "INVALID_CGM_AGP_METRICS",
                "CGM percentages must lie in [0, 100] with TBR<54 <= TBR<70, positive CV%, and valid mean glucose.",
                provenanceId,
                CgmConsensusCitation);
        }

        decimal gmi = DecimalMath.Round(3.31m + (0.02392m * meanMgDl!.Value), 2);
        bool tirOk = input.TimeInRange70To180Percent > 70m;
        bool tbr70Ok = input.TimeBelowRangeUnder70Percent < 4m;
        bool tbr54Ok = input.TimeBelowRangeUnder54Percent < 1m;
        bool cvOk = input.CoefficientOfVariationPercent <= 36m;
        List<string> flags = BuildCgmActionFlags(input, tirOk, tbr70Ok, tbr54Ok, cvOk);

        return CalculationOutcome.Success(
            new CgmAgpAssessmentResult(meanMgDl.Value, meanMmolL!.Value, gmi, tirOk, tbr70Ok, tbr54Ok, cvOk, flags),
            provenanceId,
            CgmConsensusCitation);
    }

    /// <summary>
    /// Stages KDIGO 2024 cardiorenal risk across <c>G1..G5</c> (<c>eGFR</c>) and <c>A1..A3</c> (<c>uACR</c>).
    /// </summary>
    /// <param name="egfrMlMinPer173M2">Estimated GFR in <c>mL/min/1.73m^2</c> (<c>&gt; 0m</c>).</param>
    /// <param name="uacrValue">Optional urine albumin-to-creatinine ratio.</param>
    /// <param name="uacrUnit">Unit of <paramref name="uacrValue"/> (<c>mg/g</c> or <c>mg/mmol</c>).</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> containing <see cref="KdigoCardiorenalRiskResult"/>.</returns>
    public static CalculationOutcome<KdigoCardiorenalRiskResult> StageKdigoCardiorenalRisk(
        decimal egfrMlMinPer173M2,
        decimal? uacrValue = null,
        string? uacrUnit = "mg/g")
    {
        string provenanceId = CalculationProvenance.ComputeId(
            "kdigo-2024-cardiorenal-matrix",
            ("egfr", CalculationProvenance.FormatDecimal(egfrMlMinPer173M2)),
            ("uacr", CalculationProvenance.FormatNullableDecimal(uacrValue)),
            ("uacrU", uacrUnit ?? string.Empty));

        if (egfrMlMinPer173M2 is <= 0m or > 250m || !TryNormalizeUacrMgPerG(uacrValue, uacrUnit, out decimal? uacrMgPerG))
        {
            return CalculationOutcome.Failure<KdigoCardiorenalRiskResult>(
                "INVALID_KDIGO_INPUTS",
                "eGFR must be in (0, 250] mL/min/1.73m^2 and optional uACR must be >= 0 in mg/g or mg/mmol.",
                provenanceId,
                Kdigo2024Citation);
        }

        string gStage = ClassifyGfrStage(egfrMlMinPer173M2);
        string aStage = ClassifyAlbuminuriaStage(uacrMgPerG);
        KdigoRiskCategory risk = ResolveKdigoMatrixRisk(gStage, aStage);
        bool nephrologyReferral = egfrMlMinPer173M2 < 30m || string.Equals(aStage, "A3", StringComparison.Ordinal);
        List<string> flags = BuildKdigoDiscussionFlags(egfrMlMinPer173M2, aStage, nephrologyReferral);

        return CalculationOutcome.Success(
            new KdigoCardiorenalRiskResult(
                DecimalMath.Round(egfrMlMinPer173M2, 2),
                gStage,
                uacrMgPerG,
                aStage,
                risk,
                nephrologyReferral,
                flags),
            provenanceId,
            Kdigo2024Citation);
    }

    private static bool TryNormalizeGlucosePair(
        decimal? rawValue,
        string? rawUnit,
        out decimal? mgDl,
        out decimal? mmolL)
    {
        mgDl = null;
        mmolL = null;
        if (!rawValue.HasValue)
        {
            return true;
        }

        if (rawValue.Value <= 0m)
        {
            return false;
        }

        string unit = (rawUnit ?? "mmol/L").Trim();
        if (unit.Equals("mg/dL", StringComparison.OrdinalIgnoreCase) || unit.Equals("mg/dl", StringComparison.OrdinalIgnoreCase))
        {
            if (rawValue.Value > 1800m)
            {
                return false;
            }

            mgDl = DecimalMath.Round(rawValue.Value, 1);
            mmolL = DecimalMath.Round(rawValue.Value / GlucoseMgDlPerMmolL, 2);
            return true;
        }

        if (unit.Equals("mmol/L", StringComparison.OrdinalIgnoreCase) || unit.Equals("ммоль/л", StringComparison.OrdinalIgnoreCase))
        {
            if (rawValue.Value > 100m)
            {
                return false;
            }

            mmolL = DecimalMath.Round(rawValue.Value, 2);
            mgDl = DecimalMath.Round(rawValue.Value * GlucoseMgDlPerMmolL, 1);
            return true;
        }

        return false;
    }

    private static bool TryNormalizeHbA1c(
        decimal? rawValue,
        string? rawUnit,
        out decimal? ngspPercent,
        out decimal? ifccMmolMol)
    {
        ngspPercent = null;
        ifccMmolMol = null;
        if (!rawValue.HasValue)
        {
            return true;
        }

        string unit = (rawUnit ?? "%").Trim();
        if (unit is "%" or "NGSP" or "ngsp")
        {
            if (rawValue.Value is < 3.0m or > 25.0m)
            {
                return false;
            }

            ngspPercent = DecimalMath.Round(rawValue.Value, 2);
            ifccMmolMol = DecimalMath.Round((rawValue.Value - 2.152m) / 0.09148m, 1);
            return true;
        }

        if (unit.Equals("mmol/mol", StringComparison.OrdinalIgnoreCase) || unit.Equals("ммоль/моль", StringComparison.OrdinalIgnoreCase))
        {
            if (rawValue.Value is < 9m or > 240m)
            {
                return false;
            }

            ifccMmolMol = DecimalMath.Round(rawValue.Value, 1);
            ngspPercent = DecimalMath.Round((0.09148m * rawValue.Value) + 2.152m, 2);
            return true;
        }

        return false;
    }

    private static (decimal? MgDl, decimal? MmolL) ComputeEstimatedAverageGlucose(decimal? a1cNgspPercent)
    {
        if (!a1cNgspPercent.HasValue)
        {
            return (null, null);
        }

        decimal eagMgDl = DecimalMath.Round((28.7m * a1cNgspPercent.Value) - 46.7m, 1);
        decimal eagMmolL = DecimalMath.Round(eagMgDl / GlucoseMgDlPerMmolL, 2);
        return (eagMgDl, eagMmolL);
    }

    private static HomaIrResult? TryComputeIntegratedHomaIr(GlycemicAssessmentInput input, decimal? fpgMmolL)
    {
        if (!fpgMmolL.HasValue || !input.FastingInsulin.HasValue)
        {
            return null;
        }

        CalculationOutcome<HomaIrResult> outcome = ClinicalCalculators.ComputeHomaIr(
            fpgMmolL.Value,
            "mmol/L",
            input.FastingInsulin.Value,
            input.InsulinUnit ?? "uIU/mL",
            input.Age);
        return outcome.IsSuccess ? outcome.Value : null;
    }

    private static GlycemicStratum ClassifyGlycemicStratum(decimal? fpgMgDl, decimal? a1cNgsp, decimal? ogttMgDl)
    {
        if (fpgMgDl is < 70m)
        {
            return GlycemicStratum.HypoglycemiaAlert;
        }

        if (fpgMgDl is >= 250m || ogttMgDl is >= 300m || a1cNgsp is >= 10.0m)
        {
            return GlycemicStratum.SevereHyperglycemiaOrCrisisRisk;
        }

        if (fpgMgDl is >= 126m || a1cNgsp is >= 6.5m || ogttMgDl is >= 200m)
        {
            return GlycemicStratum.DiabetesRange;
        }

        if (fpgMgDl is >= 100m || a1cNgsp is >= 5.7m || ogttMgDl is >= 140m)
        {
            return GlycemicStratum.Prediabetes;
        }

        return GlycemicStratum.Normoglycemia;
    }

    private static List<string> EvaluateHbA1cDiscordance(
        GlycemicAssessmentInput input,
        decimal? fpgMgDl,
        decimal? meanMgDl,
        decimal? a1cNgsp,
        decimal? eagMgDl)
    {
        var reasons = new List<string>();
        if (!a1cNgsp.HasValue || !eagMgDl.HasValue)
        {
            return reasons;
        }

        if (meanMgDl.HasValue && decimal.Abs(eagMgDl.Value - meanMgDl.Value) >= 27m)
        {
            reasons.Add("EAG_VS_MEASURED_MEAN_GLUCOSE_GAP_GE_27_MGDL");
        }

        bool hasRbcConfounder = AppendRbcConfounders(input, reasons);
        if (fpgMgDl.HasValue)
        {
            bool opposingHighA1c = a1cNgsp.Value >= 6.5m && fpgMgDl.Value < 100m;
            bool opposingLowA1c = a1cNgsp.Value < 5.7m && fpgMgDl.Value >= 126m;
            bool wideFpgGapWithConfounder = hasRbcConfounder && decimal.Abs(eagMgDl.Value - fpgMgDl.Value) >= 35m;
            if (opposingHighA1c || opposingLowA1c || wideFpgGapWithConfounder)
            {
                reasons.Add("HBA1C_FASTING_GLUCOSE_STRATUM_DISCORDANCE_CONSIDER_FRUCTOSAMINE_OR_CGM");
            }
        }

        return reasons;
    }

    private static bool AppendRbcConfounders(GlycemicAssessmentInput input, List<string> reasons)
    {
        bool any = false;
        if (input.HasIronDeficiencyOrLowFerritin)
        {
            reasons.Add("IRON_DEFICIENCY_MAY_FALSELY_ELEVATE_HBA1C");
            any = true;
        }

        if (input.McvFl is < 80m)
        {
            reasons.Add("MICROCYTOSIS_LOW_MCV_HBA1C_CONFOUNDER");
            any = true;
        }
        else if (input.McvFl is > 100m)
        {
            reasons.Add("MACROCYTOSIS_HIGH_MCV_HBA1C_CONFOUNDER");
            any = true;
        }

        if (input.HasHemolysisOrHemoglobinopathy)
        {
            reasons.Add("HEMOLYSIS_OR_HEMOGLOBINOPATHY_SHORTENED_RBC_LIFESPAN");
            any = true;
        }

        if (input.EgfrMlMinPer173M2 is < 60m)
        {
            reasons.Add("CKD_ALTERED_ERYTHROCYTE_TURNOVER_HBA1C_CONFOUNDER");
            any = true;
        }

        return any;
    }

    private static List<string> BuildPhenotypeAndSafetyFlags(
        GlycemicAssessmentInput input,
        decimal? fpgMgDl,
        decimal? a1cNgsp,
        decimal? ogttMgDl,
        HomaIrResult? homaIr)
    {
        var flags = new List<string> { "NEVER_AUTONOMOUSLY_STOP_INSULIN_OR_ALTER_PRESCRIPTION_DOSES" };
        if (fpgMgDl is < 54m)
        {
            flags.Add("LEVEL_2_CLINICALLY_SIGNIFICANT_HYPOGLYCEMIA_UNDER_54_MGDL");
        }
        else if (fpgMgDl is < 70m)
        {
            flags.Add("LEVEL_1_HYPOGLYCEMIA_ALERT_UNDER_70_MGDL");
        }

        if (fpgMgDl is >= 250m || a1cNgsp is >= 10.0m)
        {
            flags.Add("CATABOLIC_OR_KETOSIS_SCREEN_INDICATED_CHECK_KETONES_AND_AUTOANTIBODIES");
        }

        if (fpgMgDl is >= 100m and <= 144m
            && (!a1cNgsp.HasValue || a1cNgsp.Value is >= 5.6m and <= 7.6m)
            && (!ogttMgDl.HasValue || (ogttMgDl.Value - fpgMgDl.Value) < 54m)
            && (homaIr is null || homaIr.HomaIr < 2.5m))
        {
            flags.Add("CONSIDER_GCK_MODY_PHENOTYPE_IF_STABLE_MILD_FASTING_HYPERGLYCEMIA");
        }

        if ((input.Age.Years < 35 && (fpgMgDl is >= 126m || a1cNgsp is >= 6.5m))
            || (a1cNgsp is >= 8.5m && (homaIr is null || homaIr.HomaIr < 2.0m)))
        {
            flags.Add("CONSIDER_AUTOIMMUNE_T1D_LADA_PANEL_GAD65_IA2_ZNT8_AND_PAIRED_CPEPTIDE");
        }

        return flags;
    }

    private static List<string> BuildCgmActionFlags(
        CgmAgpInput input,
        bool tirOk,
        bool tbr70Ok,
        bool tbr54Ok,
        bool cvOk)
    {
        var flags = new List<string>();
        if (!tbr70Ok || !tbr54Ok)
        {
            flags.Add("HYPOGLYCEMIA_PRIORITY_REDUCE_TBR_FIRST");
        }

        if (!cvOk)
        {
            flags.Add("HIGH_GLYCEMIC_VARIABILITY_CV_OVER_36_PERCENT");
        }

        if (!tirOk)
        {
            flags.Add("SUBOPTIMAL_TIME_IN_RANGE_UNDER_70_PERCENT");
        }

        if (input.TimeAboveRangeOver250Percent is >= 5m)
        {
            flags.Add("EXCESS_LEVEL_2_HYPERGLYCEMIA_TAR_OVER_250");
        }

        return flags;
    }

    private static bool TryNormalizeUacrMgPerG(decimal? rawValue, string? rawUnit, out decimal? uacrMgPerG)
    {
        uacrMgPerG = null;
        if (!rawValue.HasValue)
        {
            return true;
        }

        if (rawValue.Value < 0m)
        {
            return false;
        }

        string unit = (rawUnit ?? "mg/g").Trim();
        if (unit.Equals("mg/g", StringComparison.OrdinalIgnoreCase) || unit.Equals("ug/mg", StringComparison.OrdinalIgnoreCase))
        {
            uacrMgPerG = DecimalMath.Round(rawValue.Value, 1);
            return true;
        }

        if (unit.Equals("mg/mmol", StringComparison.OrdinalIgnoreCase) || unit.Equals("мг/ммоль", StringComparison.OrdinalIgnoreCase))
        {
            uacrMgPerG = DecimalMath.Round(rawValue.Value * UacrMgPerGPerMgPerMmol, 1);
            return true;
        }

        return false;
    }

    private static string ClassifyGfrStage(decimal egfr) =>
        egfr switch
        {
            >= 90m => "G1",
            >= 60m => "G2",
            >= 45m => "G3a",
            >= 30m => "G3b",
            >= 15m => "G4",
            _ => "G5",
        };

    private static string ClassifyAlbuminuriaStage(decimal? uacrMgPerG) =>
        uacrMgPerG switch
        {
            null => "A_UNMEASURED",
            < 30m => "A1",
            <= 300m => "A2",
            _ => "A3",
        };

    private static KdigoRiskCategory ResolveKdigoMatrixRisk(string gStage, string aStage) =>
        (gStage, aStage) switch
        {
            ("G4" or "G5", _) => KdigoRiskCategory.VeryHighRisk,
            ("G3b", "A2" or "A3") => KdigoRiskCategory.VeryHighRisk,
            ("G3a", "A3") => KdigoRiskCategory.VeryHighRisk,
            ("G3b", _) => KdigoRiskCategory.HighRisk,
            ("G3a", "A2") => KdigoRiskCategory.HighRisk,
            ("G1" or "G2", "A3") => KdigoRiskCategory.HighRisk,
            ("G3a", _) => KdigoRiskCategory.ModeratelyIncreasedRisk,
            ("G1" or "G2", "A2") => KdigoRiskCategory.ModeratelyIncreasedRisk,
            _ => KdigoRiskCategory.LowRisk,
        };

    private static List<string> BuildKdigoDiscussionFlags(decimal egfr, string aStage, bool nephrologyReferral)
    {
        var flags = new List<string>();
        if (string.Equals(aStage, "A_UNMEASURED", StringComparison.Ordinal))
        {
            flags.Add("ORDER_ANNUAL_URINE_ALBUMIN_TO_CREATININE_RATIO_UACR");
        }

        if (egfr >= 20m && (egfr < 60m || string.Equals(aStage, "A2", StringComparison.Ordinal) || string.Equals(aStage, "A3", StringComparison.Ordinal)))
        {
            flags.Add("DISCUSS_SGLT2I_AND_GLP1RA_CARDIORENAL_ORGAN_PROTECTION_WITH_CLINICIAN");
            flags.Add("DISCUSS_ACEI_ARB_TITRATION_AND_NONSTEROIDAL_MRA_ELIGIBILITY_WITH_CLINICIAN");
        }

        if (nephrologyReferral)
        {
            flags.Add("NEPHROLOGY_REFERRAL_INDICATED_KDIGO_G4_G5_OR_A3");
        }

        return flags;
    }
}
