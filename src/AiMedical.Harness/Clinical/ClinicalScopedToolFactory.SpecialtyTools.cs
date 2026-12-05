using System.Globalization;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.Nutrition;
using AiMedical.ClinicalEngine.Provenance;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Harness.Abstractions;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Clinical;

public static partial class ClinicalScopedToolFactory
{
    private static List<AIFunction> CreateTriageSpecialtyTools(ClinicalScopedToolContext ctx) =>
        ctx.ActivePersona == SpecialistPersonaKind.GeneralPhysician
            ? [CreateReferToSpecialistTool(ctx)]
            : [];

    private static List<AIFunction> CreateDomainSpecialtyCalculatorTools(ClinicalScopedToolContext ctx) =>
    [
        CreateAssessGlycemicAndCardiorenalStatusTool(ctx),
        CreateComputeNutritionEnergyAndMacrosTool(ctx),
        CreateEvaluateDrugNutrientInteractionsTool(ctx),
        CreateEvaluateMicronutrientUlSafetyTool(ctx),
        CreateGetTrainingLoadSummaryForNutritionTool(ctx),
    ];

    private static List<AIFunction> CreatePersonaSynthesisSpecialtyTools(ClinicalScopedToolContext ctx) =>
        ctx.ActivePersona switch
        {
            SpecialistPersonaKind.GeneralPhysician => [CreateReferToSpecialistTool(ctx), CreateAssessGlycemicAndCardiorenalStatusTool(ctx)],
            SpecialistPersonaKind.Diabetologist => [CreateAssessGlycemicAndCardiorenalStatusTool(ctx)],
            SpecialistPersonaKind.Nutritionist =>
            [
                CreateComputeNutritionEnergyAndMacrosTool(ctx),
                CreateEvaluateDrugNutrientInteractionsTool(ctx),
                CreateEvaluateMicronutrientUlSafetyTool(ctx),
                CreateGetTrainingLoadSummaryForNutritionTool(ctx),
            ],
            _ => [],
        };

    private static AIFunction CreateReferToSpecialistTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (
                string requestedSpecialtyCode,
                string referralReasonLocalized,
                string clinicalHandoffSummary,
                string[]? citedProvenanceOrObservationIds = null) =>
                ExecuteReferToSpecialist(ctx, requestedSpecialtyCode, referralReasonLocalized, clinicalHandoffSummary, citedProvenanceOrObservationIds),
            name: "refer_to_specialist",
            description: "Emits a structured General Physician subspecialty referral ('diabetologist', 'nutritionist', 'personal_trainer', 'cardiologist', 'nephrologist', 'gastroenterologist', 'dermatologist', 'hematologist', 'endocrinologist') citing verified in-turn ObservationIds or CalculationProvenanceIds.");

    private static object ExecuteReferToSpecialist(
        ClinicalScopedToolContext ctx,
        string requestedSpecialtyCode,
        string referralReasonLocalized,
        string clinicalHandoffSummary,
        string[]? citedIds)
    {
        string normalizedCode = SpecialistPersonaPromptCatalog.NormalizeRequestedSpecialtyCode(requestedSpecialtyCode);
        if (string.IsNullOrWhiteSpace(normalizedCode) || string.Equals(normalizedCode, "general_physician", StringComparison.Ordinal))
        {
            return new { Status = "rejected", ErrorCode = "INVALID_SPECIALTY_REFERRAL_CODE" };
        }

        string scrubbedReason = ctx.PiiScrubber.Scrub(referralReasonLocalized ?? string.Empty, ctx.KnownPatientNames).Trim();
        string scrubbedHandoff = ctx.PiiScrubber.Scrub(clinicalHandoffSummary ?? string.Empty, ctx.KnownPatientNames).Trim();
        List<string> resolvedCitations = ResolveReferralCitations(ctx.Ledger, citedIds);

        var referral = new SpecialistReferralDto(normalizedCode, scrubbedReason, scrubbedHandoff, resolvedCitations);
        ctx.Ledger.RecordReferral(referral);

        string provId = CalculationProvenance.ComputeId("gp-specialist-referral-v1", ("spec", normalizedCode), ("cnt", resolvedCitations.Count.ToString(CultureInfo.InvariantCulture)));
        ctx.Ledger.RecordCalculation(provId, $"SpecialistReferral(Target={normalizedCode}, Citations={resolvedCitations.Count})");

        bool installedLocally = normalizedCode is "diabetologist" or "nutritionist" or "personal_trainer";
        return new
        {
            Status = "recorded",
            RequestedSpecialtyCode = normalizedCode,
            InstalledLocally = installedLocally,
            CalculationProvenanceId = provId,
            CitedProvenanceOrObservationIds = resolvedCitations,
        };
    }

    private static List<string> ResolveReferralCitations(ClinicalTurnLedger ledger, string[]? rawIds)
    {
        var valid = new List<string>();
        if (rawIds is { Length: > 0 })
        {
            foreach (string raw in rawIds.Where(static s => !string.IsNullOrWhiteSpace(s)))
            {
                string trimmed = NormalizeCitationCandidate(raw.Trim());
                if (IsKnownLedgerCitation(ledger, trimmed) && !valid.Contains(trimmed, StringComparer.Ordinal))
                {
                    valid.Add(trimmed);
                }
            }
        }

        if (valid.Count == 0 && ledger.ObservationsById.Count > 0)
        {
            valid.Add(UuidV7.FormatCanonical(ledger.ObservationsById.Keys.First()));
        }

        if (valid.Count == 0 && ledger.CalculationsByProvenanceId.Count > 0)
        {
            valid.Add(ledger.CalculationsByProvenanceId.Keys.First());
        }

        return valid;
    }

    private static string NormalizeCitationCandidate(string token) =>
        token.StartsWith("obs:", StringComparison.OrdinalIgnoreCase)
            ? token[4..]
            : token;

    private static bool IsKnownLedgerCitation(ClinicalTurnLedger ledger, string token) =>
        ledger.CalculationsByProvenanceId.ContainsKey(token)
        || (Guid.TryParse(token, out Guid guid) && (ledger.ObservationsById.ContainsKey(guid) || ledger.DocumentsById.ContainsKey(guid) || ledger.EvidenceChunksById.ContainsKey(guid)));

    private static AIFunction CreateAssessGlycemicAndCardiorenalStatusTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (
                decimal? fastingGlucose = null,
                string? fastingGlucoseUnit = null,
                decimal? hbA1c = null,
                string? hbA1cUnit = null,
                decimal? twoHourOgttGlucose = null,
                decimal? fastingInsulinUiuMl = null,
                decimal? meanMeasuredGlucose = null,
                decimal? egfrMlMinPer173M2 = null,
                decimal? uacrValue = null,
                string? uacrUnit = null,
                decimal? cgmTimeInRangePercent = null,
                decimal? cgmTimeBelow70Percent = null,
                decimal? cgmTimeBelow54Percent = null,
                decimal? cgmCvPercent = null) =>
            ExecuteAssessGlycemicAndCardiorenal(
                ctx,
                fastingGlucose,
                fastingGlucoseUnit,
                hbA1c,
                hbA1cUnit,
                twoHourOgttGlucose,
                fastingInsulinUiuMl,
                meanMeasuredGlucose,
                egfrMlMinPer173M2,
                uacrValue,
                uacrUnit,
                cgmTimeInRangePercent,
                cgmTimeBelow70Percent,
                cgmTimeBelow54Percent,
                cgmCvPercent),
            name: "assess_glycemic_and_cardiorenal_status",
            description: "Deterministically evaluates ADA 2026 glycemic strata, NGSP/IFCC HbA1c, ADAG eAG vs measured glucose discordance, HOMA-IR, CGM AGP (TIR/TBR/CV/GMI), and KDIGO 2024 eGFR x uACR cardiorenal risk.");

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Flat tool schema projection into GlycemicAssessmentCalculator.")]
    private static object ExecuteAssessGlycemicAndCardiorenal(
        ClinicalScopedToolContext ctx,
        decimal? fastingGlucose,
        string? fastingGlucoseUnit,
        decimal? hbA1c,
        string? hbA1cUnit,
        decimal? twoHourOgttGlucose,
        decimal? fastingInsulinUiuMl,
        decimal? meanMeasuredGlucose,
        decimal? egfrMlMinPer173M2,
        decimal? uacrValue,
        string? uacrUnit,
        decimal? cgmTir,
        decimal? cgmTbr70,
        decimal? cgmTbr54,
        decimal? cgmCv)
    {
        ExactClinicalAge age = ResolveCurrentAge(ctx);
        IReadOnlyList<LabObservationRecord> labs = ctx.Ledger.ObservationsById.Values.ToList();
        decimal? ferritin = SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "2276-4");
        decimal? mcv = SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "787-2");
        decimal? resolvedFpg = fastingGlucose ?? SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "1558-6", "2345-7");
        decimal? resolvedA1c = hbA1c ?? SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "4548-4", "59261-8");
        decimal? resolvedEgfr = egfrMlMinPer173M2 ?? SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "62238-1", "48642-3");

        CalculationOutcome<GlycemicAssessmentResult> glycemic = GlycemicAssessmentCalculator.EvaluateGlycemicStatus(
            new GlycemicAssessmentInput(
                age,
                resolvedFpg,
                fastingGlucoseUnit ?? "mmol/L",
                resolvedA1c,
                hbA1cUnit ?? "%",
                twoHourOgttGlucose,
                "mmol/L",
                fastingInsulinUiuMl,
                "uIU/mL",
                meanMeasuredGlucose,
                fastingGlucoseUnit ?? "mmol/L",
                HasIronDeficiencyOrLowFerritin: ferritin is < 30m,
                McvFl: mcv,
                EgfrMlMinPer173M2: resolvedEgfr));
        RecordGlycemicOutcomeInLedger(ctx.Ledger, glycemic);

        CalculationOutcome<CgmAgpAssessmentResult>? cgm = EvaluateOptionalCgm(ctx.Ledger, meanMeasuredGlucose, fastingGlucoseUnit, cgmTir, cgmTbr70, cgmTbr54, cgmCv);
        CalculationOutcome<KdigoCardiorenalRiskResult>? kdigo = EvaluateOptionalKdigo(ctx.Ledger, resolvedEgfr, uacrValue, uacrUnit);
        return new { Glycemic = glycemic, CgmAgp = cgm, KdigoCardiorenal = kdigo };
    }

    private static void RecordGlycemicOutcomeInLedger(ClinicalTurnLedger ledger, CalculationOutcome<GlycemicAssessmentResult> outcome)
    {
        string summary = outcome.IsSuccess && outcome.Value is { } v
            ? string.Create(CultureInfo.InvariantCulture, $"GlycemicAssessment(Stratum={v.Stratum}, HbA1c={v.HbA1cNgspPercent}%, eAG={v.EstimatedAvgGlucoseMmolL} mmol/L, Discordance={v.IsHbA1cDiscordanceSuspected})")
            : $"GlycemicAssessment({outcome.ErrorCode})";
        ledger.RecordCalculation(outcome.CalculationProvenanceId, summary);
    }

    private static CalculationOutcome<CgmAgpAssessmentResult>? EvaluateOptionalCgm(
        ClinicalTurnLedger ledger,
        decimal? meanGlucose,
        string? glucoseUnit,
        decimal? tir,
        decimal? tbr70,
        decimal? tbr54,
        decimal? cv)
    {
        if (!meanGlucose.HasValue || !tir.HasValue || !tbr70.HasValue || !cv.HasValue)
        {
            return null;
        }

        CalculationOutcome<CgmAgpAssessmentResult> cgm = GlycemicAssessmentCalculator.EvaluateCgmAmbulatoryProfile(
            new CgmAgpInput(meanGlucose.Value, glucoseUnit ?? "mmol/L", tir.Value, tbr70.Value, tbr54 ?? 0m, cv.Value));
        ledger.RecordCalculation(cgm.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"CgmAgp(GMI={cgm.Value?.GlucoseManagementIndicatorPercent}%, TIR_OK={cgm.Value?.MeetsTimeInRangeTarget})"));
        return cgm;
    }

    private static CalculationOutcome<KdigoCardiorenalRiskResult>? EvaluateOptionalKdigo(
        ClinicalTurnLedger ledger,
        decimal? egfr,
        decimal? uacr,
        string? uacrUnit)
    {
        if (!egfr.HasValue)
        {
            return null;
        }

        CalculationOutcome<KdigoCardiorenalRiskResult> kdigo = GlycemicAssessmentCalculator.StageKdigoCardiorenalRisk(egfr.Value, uacr, uacrUnit ?? "mg/g");
        ledger.RecordCalculation(kdigo.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"KdigoCardiorenal({kdigo.Value?.GfrCategory}/{kdigo.Value?.AlbuminuriaCategory}: {kdigo.Value?.RiskCategory})"));
        return kdigo;
    }

    private static AIFunction CreateComputeNutritionEnergyAndMacrosTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (
                decimal? weightKg = null,
                decimal? heightCm = null,
                decimal? leanBodyMassKg = null,
                string? palCategory = null,
                bool palIncludesStructuredTraining = true,
                decimal? loggedTrainingKcalPerDay = null,
                string? energyGoal = null,
                decimal? egfrMlMinPer173M2 = null,
                bool activeResistanceTraining = false,
                bool activeGlp1RaTherapy = false,
                bool userRequestedHighProtein = false,
                bool hasElevatedLipids = false,
                bool hasHypertensionOrCkd = false,
                bool isPregnantOrLactating = false,
                CancellationToken ct = default) =>
            await ExecuteNutritionEnergyAndMacrosAsync(
                ctx,
                weightKg,
                heightCm,
                leanBodyMassKg,
                palCategory,
                palIncludesStructuredTraining,
                loggedTrainingKcalPerDay,
                energyGoal,
                egfrMlMinPer173M2,
                activeResistanceTraining,
                activeGlp1RaTherapy,
                userRequestedHighProtein,
                hasElevatedLipids,
                hasHypertensionOrCkd,
                isPregnantOrLactating,
                ct).ConfigureAwait(false),
            name: "compute_nutrition_energy_and_macros",
            description: "Deterministically computes Resting & Total Energy Expenditure (Mifflin-St Jeor, Cunningham, pediatric Schofield with <18y deficit block) and condition-stratified KDIGO/ISSN/GLP-1/PROT-AGE protein, fiber, AHA <6% sat-fat, and sodium targets.");

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Flat tool schema binding deterministic energy, red-flag, and macronutrient calculators.")]
    private static async Task<object> ExecuteNutritionEnergyAndMacrosAsync(
        ClinicalScopedToolContext ctx,
        decimal? weightKg,
        decimal? heightCm,
        decimal? leanBodyMassKg,
        string? palCategory,
        bool palIncludesStructuredTraining,
        decimal? loggedTrainingKcalPerDay,
        string? energyGoal,
        decimal? egfrMlMinPer173M2,
        bool activeResistanceTraining,
        bool activeGlp1RaTherapy,
        bool userRequestedHighProtein,
        bool hasElevatedLipids,
        bool hasHypertensionOrCkd,
        bool isPregnantOrLactating,
        CancellationToken ct)
    {
        ExactClinicalAge age = ResolveCurrentAge(ctx);
        IReadOnlyList<AnthropometricEntry> anthro = await ctx.Scope.GetAnthropometricsAsync(null, null, 20, ct).ConfigureAwait(false);
        ctx.Ledger.RecordAnthropometrics(anthro);
        AnthropometricEntry? latestAnthro = anthro.OrderByDescending(static a => a.MeasuredAtUtc).FirstOrDefault();

        decimal? w = weightKg ?? latestAnthro?.WeightKg;
        decimal? h = heightCm ?? latestAnthro?.HeightCm;
        if (w is not > 0m || h is not > 0m)
        {
            return new { IsSuccess = false, ErrorCode = "MISSING_WEIGHT_OR_HEIGHT", Message = "WeightKg and HeightCm are required for deterministic energy/macro calculation." };
        }

        (decimal? loss30, decimal? loss180) = SpecialtyClinicalDossierBuilder.ComputeRecentWeightLossPercentages(anthro, ctx.TimeProvider.GetUtcNow());
        CalculationOutcome<NutritionRedFlagAssessment> redFlags = NutritionCalculators.EvaluateNutritionRedFlags(
            new NutritionRedFlagInput(age, w, h, loss30, loss180, isPregnantOrLactating));
        ctx.Ledger.RecordCalculation(redFlags.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"NutritionRedFlags(DeficitBlocked={redFlags.Value?.AutonomousCaloricDeficitBlocked})"));

        CalculationOutcome<EnergyRequirementResult> energy = NutritionCalculators.ComputeEnergyRequirements(
            new NutritionEnergyInput(
                age,
                ResolveSexAtBirth(ctx),
                w.Value,
                h.Value,
                ParsePalCategory(palCategory),
                palIncludesStructuredTraining,
                ParseEnergyGoal(energyGoal),
                leanBodyMassKg,
                 null,
                loggedTrainingKcalPerDay,
                isPregnantOrLactating,
                redFlags.Value?.AutonomousCaloricDeficitBlocked ?? false));
        ctx.Ledger.RecordCalculation(energy.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"NutritionEnergy({energy.Value?.EquationUsed}: REE={energy.Value?.RestingEnergyExpenditureKcal}, TEE={energy.Value?.TotalEnergyExpenditureKcal}, Target={energy.Value?.RecommendedTargetKcalPerDay}, Blocked={energy.Value?.CaloricDeficitBlocked})"));
        if (!energy.IsSuccess || energy.Value is null)
        {
            return new { RedFlags = redFlags, Energy = energy, Macros = (object?)null };
        }

        IReadOnlyList<LabObservationRecord> labs = ctx.Ledger.ObservationsById.Values.ToList();
        PatientProfile profile = ctx.Ledger.LatestPatientProfile ?? await ctx.Scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
        decimal? resolvedEgfr = egfrMlMinPer173M2 ?? SpecialtyClinicalDossierBuilder.ResolveLatestEgfr(profile, age, labs, anthro);
        CalculationOutcome<MacronutrientEnvelopeResult> macros = NutritionCalculators.ComputeMacronutrientEnvelope(
            new MacronutrientCalculationInput(age, w.Value, h.Value, energy.Value.RecommendedTargetKcalPerDay, resolvedEgfr, false, activeResistanceTraining, activeGlp1RaTherapy, userRequestedHighProtein, hasElevatedLipids, hasHypertensionOrCkd));
        ctx.Ledger.RecordCalculation(macros.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"NutritionMacros({macros.Value?.PrimaryProteinGuideline}: {macros.Value?.ProteinMinGramsPerDay}-{macros.Value?.ProteinMaxGramsPerDay} g/d, Conflict={macros.Value?.ConflictRequiresClinicianReview})"));

        return new { RedFlags = redFlags, Energy = energy, Macros = macros };
    }

    private static PhysicalActivityLevel ParsePalCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return PhysicalActivityLevel.Sedentary;
        }

        return raw.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_') switch
        {
            "LIGHTLY_ACTIVE" or "LIGHT" => PhysicalActivityLevel.LightlyActive,
            "MODERATELY_ACTIVE" or "MODERATE" => PhysicalActivityLevel.ModeratelyActive,
            "ACTIVE" or "HIGH" => PhysicalActivityLevel.Active,
            "VERY_ACTIVE" or "ATHLETE" => PhysicalActivityLevel.VeryActive,
            _ => PhysicalActivityLevel.Sedentary,
        };
    }

    private static NutritionEnergyGoalKind ParseEnergyGoal(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return NutritionEnergyGoalKind.Maintenance;
        }

        return raw.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_') switch
        {
            "DEFICIT" or "WEIGHT_LOSS" or "FAT_LOSS" or "CALORIC_DEFICIT" or "CALORIC_DEFICIT_WEIGHT_LOSS" => NutritionEnergyGoalKind.CaloricDeficitWeightLoss,
            "SURPLUS" or "GAIN" or "HYPERTROPHY" or "LEAN_MASS_GAIN_SURPLUS" => NutritionEnergyGoalKind.LeanMassGainSurplus,
            _ => NutritionEnergyGoalKind.Maintenance,
        };
    }

    private static AIFunction CreateEvaluateDrugNutrientInteractionsTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (string[]? additionalMedicationNames = null, decimal? serumPotassiumMmolL = null, decimal? egfrMlMinPer173M2 = null, CancellationToken ct = default) =>
            {
                DateTimeOffset nowUtc = ctx.TimeProvider.GetUtcNow();
                IReadOnlyList<MedicationRegimenRecord> meds = await ctx.Scope.GetMedicationsAsync(true, nowUtc, ct).ConfigureAwait(false);
                IReadOnlyList<MedicationPlanRecord> plans = await ctx.Scope.QueryMedicationPlansAsync(null, null, true, ct).ConfigureAwait(false);
                ctx.Ledger.RecordMedications(meds);

                IReadOnlyList<LabObservationRecord> labs = ctx.Ledger.ObservationsById.Values.ToList();
                PatientProfile profile = ctx.Ledger.LatestPatientProfile ?? await ctx.Scope.GetPatientProfileAsync(ct).ConfigureAwait(false);
                decimal? resolvedK = serumPotassiumMmolL ?? SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "2823-3");
                decimal? resolvedEgfr = egfrMlMinPer173M2 ?? SpecialtyClinicalDossierBuilder.ResolveLatestEgfr(profile, ResolveCurrentAge(ctx), labs, ctx.Ledger.AnthropometricsById.Values.ToList());

                CalculationOutcome<DrugNutrientEvaluationResult> outcome = NutritionCalculators.EvaluateDrugNutrientInteractions(
                    new DrugNutrientEvaluationInput(meds, plans, additionalMedicationNames, resolvedK, resolvedEgfr));
                ctx.Ledger.RecordCalculation(
                    outcome.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"DrugNutrientInteractions(Alerts={outcome.Value?.Interactions.Count ?? 0}, HighRisk={outcome.Value?.HasHighRiskInteraction})"));
                return outcome;
            },
            name: "evaluate_drug_nutrient_interactions",
            description: "Deterministically checks active MedicationRegimenRecord and MedicationPlanRecord entries for Warfarin/Vitamin K, Levothyroxine/Ca-Fe, CYP3A4 statin/grapefruit, ACEi-ARB-MRA/KCl salt-substitute hyperkalemia, Metformin/B12, bisphosphonate, and MAOI/tyramine interactions.");

    private static AIFunction CreateEvaluateMicronutrientUlSafetyTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            (
                string? nutrientCode = null,
                decimal? dailyAmount = null,
                string? unit = null,
                bool isPhysicianPrescribedTherapeutic = false,
                decimal? ferritinUgPerL = null,
                decimal? crpMgPerL = null,
                bool suspectedCeliacOrGlutenSensitivity = false,
                bool celiacSerologyCompleted = false,
                bool lowFodmapRequestedOrActive = false,
                int? lowFodmapWeeksElapsed = null) =>
            {
                ExactClinicalAge age = ResolveCurrentAge(ctx);
                IReadOnlyList<LabObservationRecord> labs = ctx.Ledger.ObservationsById.Values.ToList();
                List<MicronutrientIntakeItem> intakes = [];
                if (!string.IsNullOrWhiteSpace(nutrientCode) && dailyAmount.HasValue)
                {
                    intakes.Add(new MicronutrientIntakeItem(nutrientCode, dailyAmount.Value, unit ?? "mg", isPhysicianPrescribedTherapeutic));
                }

                decimal? resolvedFerritin = ferritinUgPerL ?? SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "2276-4");
                decimal? resolvedCrp = crpMgPerL ?? SpecialtyClinicalDossierBuilder.FindLatestLabNumeric(labs, "1988-5", "30522-7");
                CalculationOutcome<MicronutrientSafetyResult> outcome = NutritionCalculators.EvaluateMicronutrientAndSupplementSafety(
                    new MicronutrientSafetyInput(age, intakes, resolvedFerritin, resolvedCrp, suspectedCeliacOrGlutenSensitivity, celiacSerologyCompleted, lowFodmapRequestedOrActive, lowFodmapWeeksElapsed));
                ctx.Ledger.RecordCalculation(
                    outcome.CalculationProvenanceId,
                    string.Create(CultureInfo.InvariantCulture, $"MicronutrientUlSafety(Breach={outcome.Value?.HasAnyUpperLimitBreach}, FerritinMasked={outcome.Value?.FerritinMaskedByAcutePhaseCrp}, CeliacLock={outcome.Value?.CeliacPreTestGlutenLockActive})"));
                return outcome;
            },
            name: "evaluate_micronutrient_ul_safety",
            description: "Evaluates supplemental micronutrient doses against age-stratified NIH ODS and EFSA Tolerable Upper Intake Levels (Vitamin A, D, B6, Iron, Zinc, Selenium, Calcium), Ferritin+CRP acute-phase masking, celiac pre-test gluten lock, and low-FODMAP reintroduction rules.");

    private static AIFunction CreateGetTrainingLoadSummaryForNutritionTool(ClinicalScopedToolContext ctx) =>
        AIFunctionFactory.Create(
            async (int lookbackDays = 28, CancellationToken ct = default) =>
            {
                DateTimeOffset nowUtc = ctx.TimeProvider.GetUtcNow();
                NutritionTrainingLoadSummaryDto summary = await ctx.Scope
                    .GetTrainingLoadSummaryAsync(lookbackDays <= 0 ? 28 : lookbackDays, nowUtc, ct)
                    .ConfigureAwait(false);

                string provId = CalculationProvenance.ComputeId(
                    "nutrition-training-load-v1",
                    ("days", summary.LookbackDays.ToString(CultureInfo.InvariantCulture)),
                    ("sessions", summary.CompletedSessionCount.ToString(CultureInfo.InvariantCulture)),
                    ("tonnage", CalculationProvenance.FormatDecimal(summary.TotalTonnageKg)));
                ctx.Ledger.RecordCalculation(
                    provId,
                    string.Create(CultureInfo.InvariantCulture, $"TrainingLoadForNutrition(Days={summary.LookbackDays}, Sessions={summary.CompletedSessionCount}, PerWeek={summary.SessionsPerWeek}, TonnageKg={summary.TotalTonnageKg})"));

                return new
                {
                    CalculationProvenanceId = provId,
                    summary.LookbackDays,
                    ActiveGoalType = summary.ActiveGoalType?.ToString(),
                    TargetSummary = summary.TargetSummary is null ? null : ctx.PiiScrubber.Scrub(summary.TargetSummary, ctx.KnownPatientNames),
                    summary.PlannedDaysPerWeek,
                    summary.PlannedSessionMinutes,
                    summary.CompletedSessionCount,
                    summary.SessionsPerWeek,
                    summary.AverageSessionDurationMinutes,
                    summary.TotalTonnageKg,
                    summary.LatestSessionAtUtc,
                };
            },
            name: "get_training_load_summary_for_nutrition",
            description: "Reads logged Personal Trainer workout frequency, average duration, cumulative tonnage, and active training goal in strictly read-only mode so Nutritionist fuels training without double-counting PAL energy.");
}
