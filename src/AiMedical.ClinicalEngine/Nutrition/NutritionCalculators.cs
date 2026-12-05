using System.Globalization;
using AiMedical.ClinicalEngine.Internal;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Primitives;

namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Stateless, 100% deterministic clinical nutrition calculators (<c>Mifflin–St Jeor</c>, <c>Cunningham</c>, pediatric <c>Schofield</c>,
/// condition-stratified <c>KDIGO / ISSN / GLP-1 RA / PROT-AGE</c> macronutrients, <c>NIH ODS / EFSA</c> micronutrient <c>UL</c>s,
/// drug–nutrient interactions, and <c>NICE CG32</c> / malnutrition / eating-disorder safety locks) in exact <see cref="decimal"/> math (<c>SPEC-14</c>).
/// </summary>
public static partial class NutritionCalculators
{
    private const string EnergyCitation =
        "Mifflin MD, St Jeor ST, et al. A new predictive equation for resting energy expenditure in healthy individuals. Am J Clin Nutr. 1990;51(2):241-247; Cunningham JJ. A reanalysis of the factors influencing basal metabolic rate in normal adults. Am J Clin Nutr. 1980;33(11):2372-2374; Schofield WN. Predicting basal metabolic rate, new standards and review of previous work. Hum Nutr Clin Nutr. 1985;39(Suppl 1):5-41.";

    private const string MacronutrientCitation =
        "KDIGO 2024 Clinical Practice Guideline for CKD (Kidney Int. 2024;105:S117-S314); Jäger R et al. ISSN Position Stand: Protein and Exercise (J Int Soc Sports Nutr. 2017;14:20); Bauer J et al. PROT-AGE Study Group (J Am Med Dir Assoc. 2013;14:542-559); Lichtenstein AH et al. 2021 AHA Dietary Guidance (Circulation. 2021;144:e472-e487).";

    /// <summary>
    /// Computes Resting Energy Expenditure (<c>REE</c>), Total Energy Expenditure (<c>TEE</c>), and safety-gated target calories
    /// without double-counting Personal Trainer structured workouts.
    /// </summary>
    /// <param name="input">Structured anthropometric, PAL, lean-mass, and safety parameters.</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> carrying <see cref="EnergyRequirementResult"/>.</returns>
    public static CalculationOutcome<EnergyRequirementResult> ComputeEnergyRequirements(NutritionEnergyInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Age is null)
        {
            throw new ArgumentException("NutritionEnergyInput.Age must not be null.", nameof(input));
        }

        string provenanceId = ComputeEnergyProvenanceId(input);
        if (!ValidateEnergyInputs(input, out decimal palMultiplier, out string? errCode, out string? errMsg))
        {
            return CalculationOutcome.Failure<EnergyRequirementResult>(errCode!, errMsg!, provenanceId, EnergyCitation);
        }

        var caveats = new List<string>();
        (string equation, decimal ree, decimal? mifflinRee, decimal? cunninghamRee) = ComputeRestingEnergyCore(input, caveats);
        decimal addedTrainingKcal = ResolveAddedTrainingKcal(input, caveats);
        decimal tee = DecimalMath.Round((ree * palMultiplier) + addedTrainingKcal, 0);
        decimal bmi = ComputeBmiExact(input.WeightKg, input.HeightCm);
        (decimal targetKcal, bool deficitBlocked, string? blockCode) = ResolveGoalTargetKcal(input, tee, bmi, caveats);

        return CalculationOutcome.Success(
            new EnergyRequirementResult(
                EquationUsed: equation,
                RestingEnergyExpenditureKcal: ree,
                MifflinStJeorReeKcal: mifflinRee,
                CunninghamReeKcal: cunninghamRee,
                AppliedPalMultiplier: palMultiplier,
                AddedStructuredTrainingKcalPerDay: addedTrainingKcal,
                TotalEnergyExpenditureKcal: tee,
                RecommendedTargetKcalPerDay: targetKcal,
                EvaluatedBmiKgPerM2: bmi,
                CaloricDeficitBlocked: deficitBlocked,
                BlockReasonCode: blockCode,
                Caveats: caveats),
            provenanceId,
            EnergyCitation);
    }

    /// <summary>
    /// Computes condition-stratified protein (<c>g/kg/day</c> and <c>g/day</c>), dietary fiber (<c>14 g / 1,000 kcal</c>),
    /// cardiometabolic saturated fat (<c>&lt; 6%</c> kcal AHA cap), and sodium (<c>&lt; 2,000 mg/day</c>) targets,
    /// explicitly detecting non-dialysis CKD G3–G5 vs high-protein conflicts.
    /// </summary>
    /// <param name="input">Anthropometric, renal, athletic, pharmacologic, and lipid inputs.</param>
    /// <returns>A provenance-stamped <see cref="CalculationOutcome{T}"/> carrying <see cref="MacronutrientEnvelopeResult"/>.</returns>
    public static CalculationOutcome<MacronutrientEnvelopeResult> ComputeMacronutrientEnvelope(MacronutrientCalculationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Age is null)
        {
            throw new ArgumentException("MacronutrientCalculationInput.Age must not be null.", nameof(input));
        }

        string provenanceId = ComputeMacroProvenanceId(input);
        if (input.WeightKg is < 2m or > 450m || input.HeightCm is < 40m or > 260m || input.TargetEnergyKcalPerDay is < 300m or > 10000m)
        {
            return CalculationOutcome.Failure<MacronutrientEnvelopeResult>(
                "INVALID_MACRONUTRIENT_INPUTS",
                "WeightKg must be in [2, 450], HeightCm in [40, 260], and TargetEnergyKcalPerDay in [300, 10000].",
                provenanceId,
                MacronutrientCitation);
        }

        var notes = new List<string>();
        decimal bmi = ComputeBmiExact(input.WeightKg, input.HeightCm);
        (decimal dosingWeightKg, bool usedAbw) = ResolveProteinDosingWeight(input.Age, input.WeightKg, input.HeightCm, bmi, notes);
        (string guideline, decimal minPerKg, decimal maxPerKg, bool conflict, string? conflictCode) =
            ResolveProteinStratum(input, notes);

        decimal minGrams = DecimalMath.Round(dosingWeightKg * minPerKg, 1);
        decimal maxGrams = DecimalMath.Round(dosingWeightKg * maxPerKg, 1);
        decimal fiberGrams = DecimalMath.Round((input.TargetEnergyKcalPerDay / 1000m) * 14m, 1);
        if (input.HasActiveGiSymptomsOrIbs)
        {
            notes.Add("GRADUAL_FIBER_AND_HYDRATION_TITRATION_FOR_GI_TOLERANCE");
        }

        decimal satFatPct = input.HasElevatedAtherogenicLipids ? 6.0m : 10.0m;
        decimal satFatGrams = DecimalMath.Round((input.TargetEnergyKcalPerDay * (satFatPct / 100m)) / 9m, 1);
        bool ckdOrHtn = input.HasHypertensionOrCkd || (input.EgfrMlMinPer173M2 is < 60m);
        decimal maxSodiumMg = ckdOrHtn ? 2000m : 2300m;

        return CalculationOutcome.Success(
            new MacronutrientEnvelopeResult(
                PrimaryProteinGuideline: guideline,
                ProteinDosingWeightKg: dosingWeightKg,
                UsedAdjustedBodyWeightForObesity: usedAbw,
                ProteinMinGramsPerKgPerDay: minPerKg,
                ProteinMaxGramsPerKgPerDay: maxPerKg,
                ProteinMinGramsPerDay: minGrams,
                ProteinMaxGramsPerDay: maxGrams,
                ConflictRequiresClinicianReview: conflict,
                ConflictCode: conflictCode,
                DietaryFiberTargetGramsPerDay: fiberGrams,
                GradualFiberTitrationWarning: input.HasActiveGiSymptomsOrIbs,
                MaxSaturatedFatPercentKcal: satFatPct,
                MaxSaturatedFatGramsPerDay: satFatGrams,
                MaxSodiumMgPerDay: maxSodiumMg,
                GuidanceNotes: notes),
            provenanceId,
            MacronutrientCitation);
    }

    private static string ComputeEnergyProvenanceId(NutritionEnergyInput input) =>
        CalculationProvenance.ComputeId(
            "nutrition-energy-v1",
            ("ageDays", input.Age.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("sex", input.SexAtBirth.ToString()),
            ("wKg", CalculationProvenance.FormatDecimal(input.WeightKg)),
            ("hCm", CalculationProvenance.FormatDecimal(input.HeightCm)),
            ("lbm", CalculationProvenance.FormatNullableDecimal(input.LeanBodyMassKg)),
            ("pal", input.CustomPalMultiplier.HasValue ? CalculationProvenance.FormatDecimal(input.CustomPalMultiplier.Value) : input.PalCategory.ToString()),
            ("incTr", input.PalIncludesStructuredTraining ? "1" : "0"),
            ("trKcal", CalculationProvenance.FormatNullableDecimal(input.LoggedStructuredTrainingKcalPerDay)),
            ("goal", input.RequestedGoal.ToString()));

    private static string ComputeMacroProvenanceId(MacronutrientCalculationInput input) =>
        CalculationProvenance.ComputeId(
            "nutrition-macros-v1",
            ("ageDays", input.Age.TotalDays.ToString(CultureInfo.InvariantCulture)),
            ("wKg", CalculationProvenance.FormatDecimal(input.WeightKg)),
            ("hCm", CalculationProvenance.FormatDecimal(input.HeightCm)),
            ("kcal", CalculationProvenance.FormatDecimal(input.TargetEnergyKcalPerDay)),
            ("egfr", CalculationProvenance.FormatNullableDecimal(input.EgfrMlMinPer173M2)),
            ("dial", input.IsOnMaintenanceDialysis ? "1" : "0"),
            ("resTr", input.ActiveResistanceTraining ? "1" : "0"),
            ("glp1", input.ActiveGlp1RaTherapy ? "1" : "0"),
            ("hiPro", input.UserRequestedHighProtein ? "1" : "0"),
            ("lip", input.HasElevatedAtherogenicLipids ? "1" : "0"),
            ("htn", input.HasHypertensionOrCkd ? "1" : "0"));

    private static bool ValidateEnergyInputs(
        NutritionEnergyInput input,
        out decimal palMultiplier,
        out string? errorCode,
        out string? errorMessage)
    {
        errorCode = null;
        errorMessage = null;
        palMultiplier = input.CustomPalMultiplier ?? ResolvePalMultiplier(input.PalCategory);

        if (input.WeightKg is < 2m or > 450m || input.HeightCm is < 40m or > 260m)
        {
            errorCode = "ANTHROPOMETRICS_OUT_OF_BOUNDS";
            errorMessage = "WeightKg must lie in [2, 450] and HeightCm in [40, 260].";
            return false;
        }

        if (palMultiplier is < 1.10m or > 2.40m)
        {
            errorCode = "PAL_MULTIPLIER_OUT_OF_BOUNDS";
            errorMessage = "PAL multiplier must lie in [1.10, 2.40].";
            return false;
        }

        if (input.LeanBodyMassKg is decimal lbm && (lbm <= 0m || lbm >= input.WeightKg))
        {
            errorCode = "INVALID_LEAN_BODY_MASS";
            errorMessage = "LeanBodyMassKg must be positive and strictly less than total WeightKg.";
            return false;
        }

        if (input.LoggedStructuredTrainingKcalPerDay is < 0m or > 4000m)
        {
            errorCode = "INVALID_LOGGED_TRAINING_KCAL";
            errorMessage = "LoggedStructuredTrainingKcalPerDay must lie in [0, 4000].";
            return false;
        }

        return true;
    }

    private static decimal ResolvePalMultiplier(PhysicalActivityLevel category) =>
        category switch
        {
            PhysicalActivityLevel.Sedentary => 1.2m,
            PhysicalActivityLevel.LightlyActive => 1.375m,
            PhysicalActivityLevel.ModeratelyActive => 1.55m,
            PhysicalActivityLevel.Active => 1.725m,
            PhysicalActivityLevel.VeryActive => 1.9m,
            _ => 1.2m,
        };

    private static (string Equation, decimal PrimaryRee, decimal? MifflinRee, decimal? CunninghamRee) ComputeRestingEnergyCore(
        NutritionEnergyInput input,
        List<string> caveats)
    {
        if (input.Age.IsPediatric)
        {
            decimal schofield = ComputeSchofieldPediatricRee(input.Age.Years, input.SexAtBirth, input.WeightKg, input.HeightCm, caveats);
            return ("Schofield-1985-Pediatric", schofield, null, null);
        }

        decimal mifflin = ComputeAdultMifflinStJeorRee(input.Age.Years, input.SexAtBirth, input.WeightKg, input.HeightCm, caveats);
        if (input.LeanBodyMassKg is decimal lbm)
        {
            decimal cunningham = DecimalMath.Round(500m + (22m * lbm), 0);
            return ("Cunningham-1980", cunningham, mifflin, cunningham);
        }

        return ("Mifflin-St-Jeor-1990", mifflin, mifflin, null);
    }

    private static decimal ComputeAdultMifflinStJeorRee(
        int ageYears,
        SexAtBirth sex,
        decimal weightKg,
        decimal heightCm,
        List<string> caveats)
    {
        decimal baseTerm = (10m * weightKg) + (6.25m * heightCm) - (5m * ageYears);
        if (sex == SexAtBirth.Male)
        {
            return DecimalMath.Round(baseTerm + 5m, 0);
        }

        if (sex == SexAtBirth.Female)
        {
            return DecimalMath.Round(baseTerm - 161m, 0);
        }

        caveats.Add("INTERSEX_MIFFLIN_ST_JEOR_MIDPOINT_WITH_FEMALE_MALE_ENVELOPE");
        return DecimalMath.Round(baseTerm - 78m, 0);
    }

    private static decimal ComputeSchofieldPediatricRee(
        int ageYears,
        SexAtBirth sex,
        decimal weightKg,
        decimal heightCm,
        List<string> caveats)
    {
        bool male = sex == SexAtBirth.Male;
        if (sex == SexAtBirth.Intersex)
        {
            caveats.Add("INTERSEX_SCHOFIELD_AVERAGED_COEFFICIENTS");
            decimal m = ComputeSchofieldSexSpecific(ageYears, isMale: true, weightKg, heightCm);
            decimal f = ComputeSchofieldSexSpecific(ageYears, isMale: false, weightKg, heightCm);
            return DecimalMath.Round((m + f) * 0.5m, 0);
        }

        return DecimalMath.Round(ComputeSchofieldSexSpecific(ageYears, male, weightKg, heightCm), 0);
    }

    private static decimal ComputeSchofieldSexSpecific(int ageYears, bool isMale, decimal w, decimal h) =>
        ageYears switch
        {
            < 3 => isMale ? (0.167m * w) + (15.174m * h) - 617.6m : (16.252m * w) + (10.232m * h) - 413.5m,
            < 10 => isMale ? (19.59m * w) + (1.303m * h) + 414.9m : (16.969m * w) + (1.618m * h) + 371.2m,
            _ => isMale ? (16.25m * w) + (1.372m * h) + 515.5m : (8.365m * w) + (4.65m * h) + 200.0m,
        };

    private static decimal ResolveAddedTrainingKcal(NutritionEnergyInput input, List<string> caveats)
    {
        decimal logged = input.LoggedStructuredTrainingKcalPerDay ?? 0m;
        if (logged <= 0m)
        {
            return 0m;
        }

        if (input.PalIncludesStructuredTraining)
        {
            caveats.Add("STRUCTURED_TRAINING_ALREADY_INCLUDED_IN_PAL_NO_DOUBLE_COUNT");
            return 0m;
        }

        return DecimalMath.Round(logged, 0);
    }

    private static (decimal TargetKcal, bool DeficitBlocked, string? BlockCode) ResolveGoalTargetKcal(
        NutritionEnergyInput input,
        decimal tee,
        decimal bmi,
        List<string> caveats)
    {
        if (input.RequestedGoal == NutritionEnergyGoalKind.LeanMassGainSurplus)
        {
            return (DecimalMath.Round(tee + 250m, 0), false, null);
        }

        if (input.RequestedGoal != NutritionEnergyGoalKind.CaloricDeficitWeightLoss)
        {
            return (tee, false, null);
        }

        if (input.Age.IsPediatric)
        {
            caveats.Add("PEDIATRIC_GROWTH_ZSCORE_MAINTENANCE_ONLY_SUPERVISED_BY_PEDIATRICIAN_RDN");
            return (tee, true, "PEDIATRIC_AUTONOMOUS_CALORIC_DEFICIT_FORBIDDEN");
        }

        if (bmi < 18.5m)
        {
            return (tee, true, "UNDERWEIGHT_BMI_UNDER_18_5_CALORIC_DEFICIT_FORBIDDEN");
        }

        if (input.IsPregnantOrLactating)
        {
            return (tee, true, "PREGNANCY_OR_LACTATION_CALORIC_DEFICIT_FORBIDDEN");
        }

        if (input.HasMalnutritionRefeedingOrEatingDisorderFlag)
        {
            return (tee, true, "MALNUTRITION_REFEEDING_OR_EATING_DISORDER_DEFICIT_FORBIDDEN");
        }

        decimal safeFloor = input.SexAtBirth == SexAtBirth.Male ? 1500m : 1200m;
        decimal moderateDeficit = decimal.Max(safeFloor, DecimalMath.Round(tee - 400m, 0));
        return (decimal.Min(tee, moderateDeficit), false, null);
    }

    private static (decimal DosingWeightKg, bool UsedAdjustedBodyWeight) ResolveProteinDosingWeight(
        ExactClinicalAge age,
        decimal weightKg,
        decimal heightCm,
        decimal bmi,
        List<string> notes)
    {
        if (age.IsPediatric || bmi < 30.0m)
        {
            return (DecimalMath.Round(weightKg, 2), false);
        }

        decimal heightM = heightCm / 100m;
        decimal ibwBmi25 = 25m * heightM * heightM;
        decimal adjusted = DecimalMath.Round(ibwBmi25 + (0.25m * (weightKg - ibwBmi25)), 2);
        notes.Add("ADJUSTED_BODY_WEIGHT_APPLIED_FOR_BMI_GE_30");
        return (adjusted, true);
    }

    private static (string Guideline, decimal MinPerKg, decimal MaxPerKg, bool Conflict, string? ConflictCode) ResolveProteinStratum(
        MacronutrientCalculationInput input,
        List<string> notes)
    {
        if (input.EgfrMlMinPer173M2 is < 60m && !input.IsOnMaintenanceDialysis)
        {
            bool highProteinRequested = input.ActiveResistanceTraining || input.ActiveGlp1RaTherapy || input.UserRequestedHighProtein;
            if (highProteinRequested)
            {
                notes.Add("KDIGO_0_8_G_KG_CAP_CONFLICTS_WITH_HIGH_PROTEIN_REQUEST_CLINICIAN_RDN_REVIEW_REQUIRED");
                return ("KDIGO-2024-CKD-G3-G5", 0.6m, 0.8m, true, "CKD_G3_G5_PROTEIN_RESTRICTION_VS_HIGH_PROTEIN_CONFLICT");
            }

            notes.Add("KDIGO_2024_NON_DIALYSIS_CKD_G3_G5_AVOID_EXCEEDING_0_8_G_KG_DAY");
            return ("KDIGO-2024-CKD-G3-G5", 0.6m, 0.8m, false, null);
        }

        if (input.IsOnMaintenanceDialysis)
        {
            notes.Add("MAINTENANCE_DIALYSIS_REQUIRES_NEPHROLOGY_RDN_HIGHER_PROTEIN_1_0_TO_1_2_G_KG");
            return ("KDIGO-Maintenance-Dialysis-RDN", 1.0m, 1.2m, true, "DIALYSIS_REQUIRES_RENAL_RDN_SUPERVISION");
        }

        if (input.Age.IsPediatric)
        {
            decimal minPed = input.Age.Years switch
            {
                < 4 => 1.05m,
                < 14 => 0.95m,
                _ => 0.85m,
            };
            decimal maxPed = input.ActiveResistanceTraining ? 1.4m : 1.2m;
            return ("Pediatric-DRI", minPed, maxPed, false, null);
        }

        if (input.ActiveResistanceTraining)
        {
            if (input.ActiveGlp1RaTherapy)
            {
                notes.Add("GLP1_RA_SMALL_FREQUENT_LOW_FAT_MEALS_AND_HYDRATION_FOR_GI_TOLERANCE");
            }

            return ("ISSN-Resistance-Training", 1.4m, 2.0m, false, null);
        }

        if (input.ActiveGlp1RaTherapy)
        {
            notes.Add("GLP1_RA_LEAN_MASS_PRESERVATION_AND_SMALL_MEAL_HYDRATION_GUIDANCE");
            return ("GLP1-RA-LeanMass-Preservation", 1.2m, 1.6m, false, null);
        }

        if (input.Age.Years >= 65)
        {
            return ("ESPEN-PROT-AGE-OlderAdult", 1.0m, 1.2m, false, null);
        }

        return ("General-Adult-DRI", 0.8m, 1.2m, false, null);
    }

    private static decimal ComputeBmiExact(decimal weightKg, decimal heightCm)
    {
        decimal hm = heightCm / 100m;
        return DecimalMath.Round(weightKg / (hm * hm), 2);
    }
}
