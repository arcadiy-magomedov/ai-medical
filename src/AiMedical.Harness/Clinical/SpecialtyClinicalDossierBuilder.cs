using System.Globalization;
using System.Text;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.Nutrition;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Harness.Security;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Curates deterministic, PII-scrubbed subspecialty clinical dossiers for <see cref="SpecialistPersonaKind.GeneralPhysician"/>,
/// <see cref="SpecialistPersonaKind.Diabetologist"/>, and <see cref="SpecialistPersonaKind.Nutritionist"/> during turn baseline hydration (<c>SPEC-14</c>).
/// </summary>
internal static class SpecialtyClinicalDossierBuilder
{
    private static readonly string[] _glp1Tokens = ["SEMAGLUTIDE", "TIRZEPATIDE", "LIRAGLUTIDE", "DULAGLUTIDE", "EXENATIDE", "OZEMPIC", "WEGOVY", "MOUNJARO", "ZEPBOUND", "СЕМАГЛУТИД", "ТИРЗЕПАТИД", "ЛИРАГЛУТИД"];

    public static async Task<string> HydrateAndBuildAsync(
        IPatientClinicalScope scope,
        SpecialistPersonaKind activePersona,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        IReadOnlyList<AnthropometricEntry> anthro,
        DateTimeOffset nowUtc,
        string rawUserMessage,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames,
        CancellationToken ct)
    {
        decimal? latestEgfr = ResolveLatestEgfr(profile, currentAge, labs, anthro);
        return activePersona switch
        {
            SpecialistPersonaKind.Diabetologist => BuildDiabetologistDossier(currentAge, labs, meds, anthro, latestEgfr, ledger, piiScrubber, knownNames),
            SpecialistPersonaKind.Nutritionist => await BuildNutritionistDossierAsync(scope, profile, currentAge, labs, meds, anthro, latestEgfr, nowUtc, rawUserMessage, ledger, piiScrubber, knownNames, ct).ConfigureAwait(false),
            _ => BuildGeneralPhysicianCoordinatorDossier(currentAge, labs, meds, anthro, latestEgfr, ledger),
        };
    }

    internal static decimal? ResolveLatestEgfr(
        PatientProfile profile,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<AnthropometricEntry> anthro)
    {
        decimal? directEgfr = FindLatestLabNumeric(labs, "62238-1", "48642-3", "48643-1", "98979-8");
        if (directEgfr.HasValue)
        {
            return directEgfr.Value;
        }

        LabObservationRecord? scrObs = FindLatestLabObservation(labs, "2160-0");
        decimal? scrVal = scrObs?.NumericValueCanonical ?? scrObs?.NumericValueRaw;
        if (!scrVal.HasValue)
        {
            return null;
        }

        decimal? heightCm = anthro.OrderByDescending(static a => a.MeasuredAtUtc).FirstOrDefault(static a => a.HeightCm.HasValue)?.HeightCm;
        string scrUnit = scrObs!.CanonicalUcumUnit?.Value ?? scrObs.RawUnit ?? "umol/L";
        CalculationOutcome<EgfrCalculationResult> computed = ClinicalCalculators.ComputeEgfrAuto(scrVal.Value, scrUnit, currentAge, profile.SexAtBirth, heightCm);
        return computed.IsSuccess ? computed.Value?.EgfrMlMinPer173M2 : null;
    }

    internal static LabObservationRecord? FindLatestLabObservation(IReadOnlyList<LabObservationRecord> labs, params string[] loincCodes) =>
        labs
            .Where(o => o.LoincCode is not null && Array.Exists(loincCodes, code => string.Equals(o.LoincCode.Value, code, StringComparison.Ordinal)))
            .OrderByDescending(static o => o.SpecimenCollectedAtUtc)
            .FirstOrDefault();

    internal static decimal? FindLatestLabNumeric(IReadOnlyList<LabObservationRecord> labs, params string[] loincCodes)
    {
        LabObservationRecord? obs = FindLatestLabObservation(labs, loincCodes);
        return obs?.NumericValueCanonical ?? obs?.NumericValueRaw;
    }

    internal static bool HasActiveGlp1Therapy(IReadOnlyList<MedicationRegimenRecord> meds, IReadOnlyList<MedicationPlanRecord> plans)
    {
        foreach (MedicationRegimenRecord m in meds.Where(static r => r.ActiveUntilUtc is null))
        {
            string combined = $"{m.CanonicalNameEn} {m.RawDisplayName}".ToUpperInvariant();
            if (Array.Exists(_glp1Tokens, t => combined.Contains(t, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        foreach (MedicationPlanRecord p in plans.Where(static r => string.Equals(r.LifecycleStatus, "active", StringComparison.OrdinalIgnoreCase)))
        {
            string combined = $"{p.CanonicalGenericEn} {p.DisplayName}".ToUpperInvariant();
            if (Array.Exists(_glp1Tokens, t => combined.Contains(t, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    internal static (decimal? Loss30d, decimal? Loss180d) ComputeRecentWeightLossPercentages(
        IReadOnlyList<AnthropometricEntry> anthro,
        DateTimeOffset nowUtc)
    {
        List<AnthropometricEntry> weights = anthro
            .Where(static a => a.WeightKg is > 0m)
            .OrderBy(static a => a.MeasuredAtUtc)
            .ToList();
        if (weights.Count < 2)
        {
            return (null, null);
        }

        decimal currentW = weights[^1].WeightKg!.Value;
        decimal? baseline30 = weights.FirstOrDefault(a => a.MeasuredAtUtc >= nowUtc.AddDays(-35) && a.MeasuredAtUtc < weights[^1].MeasuredAtUtc)?.WeightKg;
        decimal? baseline180 = weights.FirstOrDefault(a => a.MeasuredAtUtc >= nowUtc.AddDays(-190) && a.MeasuredAtUtc < weights[^1].MeasuredAtUtc)?.WeightKg;

        decimal? loss30 = baseline30 is > 0m && baseline30.Value > currentW
            ? Math.Round(((baseline30.Value - currentW) / baseline30.Value) * 100m, 2, MidpointRounding.AwayFromZero)
            : null;
        decimal? loss180 = baseline180 is > 0m && baseline180.Value > currentW
            ? Math.Round(((baseline180.Value - currentW) / baseline180.Value) * 100m, 2, MidpointRounding.AwayFromZero)
            : null;
        return (loss30, loss180);
    }

    private static string BuildDiabetologistDossier(
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        IReadOnlyList<AnthropometricEntry> anthro,
        decimal? latestEgfr,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames)
    {
        var sb = new StringBuilder(768);
        sb.AppendLine("[SpecialtyClinicalDossier: Diabetologist — ADA 2026 & KDIGO 2024]");

        LabObservationRecord? fpgObs = FindLatestLabObservation(labs, "1558-6", "2345-7", "2339-0");
        LabObservationRecord? a1cObs = FindLatestLabObservation(labs, "4548-4", "59261-8");
        LabObservationRecord? insObs = FindLatestLabObservation(labs, "20448-7");
        decimal? ferritin = FindLatestLabNumeric(labs, "2276-4");
        decimal? mcv = FindLatestLabNumeric(labs, "787-2");
        decimal? uacr = FindLatestLabNumeric(labs, "14959-1", "9318-7", "13705-9");

        AppendDiabetologistGlycemicCalc(sb, currentAge, fpgObs, a1cObs, insObs, ferritin, mcv, latestEgfr, ledger);
        AppendDiabetologistKdigoCalc(sb, latestEgfr, uacr, labs, ledger);

        AnthropometricEntry? latestAnthro = anthro.OrderByDescending(static a => a.MeasuredAtUtc).FirstOrDefault();
        if (latestAnthro is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Anthropometrics/BP: Weight={latestAnthro.WeightKg} kg, BMI={latestAnthro.BmiKgPerM2}, Waist={latestAnthro.WaistCm} cm, BP={latestAnthro.SystolicBpMmHg}/{latestAnthro.DiastolicBpMmHg} mmHg");
        }

        string activeMeds = string.Join(", ", meds.Where(static m => m.ActiveUntilUtc is null).Select(m => piiScrubber.Scrub(m.CanonicalNameEn ?? m.RawDisplayName, knownNames)));
        sb.AppendLine(CultureInfo.InvariantCulture, $"- ActivePharmacotherapy: {(activeMeds.Length > 0 ? activeMeds : "none recorded")}");
        return sb.ToString().TrimEnd();
    }

    private static void AppendDiabetologistGlycemicCalc(
        StringBuilder sb,
        ExactClinicalAge currentAge,
        LabObservationRecord? fpgObs,
        LabObservationRecord? a1cObs,
        LabObservationRecord? insObs,
        decimal? ferritin,
        decimal? mcv,
        decimal? latestEgfr,
        ClinicalTurnLedger ledger)
    {
        decimal? fpgVal = fpgObs?.NumericValueCanonical ?? fpgObs?.NumericValueRaw;
        decimal? a1cVal = a1cObs?.NumericValueCanonical ?? a1cObs?.NumericValueRaw;
        if (!fpgVal.HasValue && !a1cVal.HasValue)
        {
            sb.AppendLine("- GlycemicBaseline: No fasting glucose or HbA1c currently on file.");
            return;
        }

        var input = new GlycemicAssessmentInput(
            Age: currentAge,
            FastingPlasmaGlucose: fpgVal,
            FastingGlucoseUnit: fpgObs?.CanonicalUcumUnit?.Value ?? fpgObs?.RawUnit ?? "mmol/L",
            HbA1cValue: a1cVal,
            HbA1cUnit: a1cObs?.CanonicalUcumUnit?.Value ?? a1cObs?.RawUnit ?? "%",
            FastingInsulin: insObs?.NumericValueCanonical ?? insObs?.NumericValueRaw,
            InsulinUnit: insObs?.CanonicalUcumUnit?.Value ?? insObs?.RawUnit ?? "uIU/mL",
            HasIronDeficiencyOrLowFerritin: ferritin is < 30m,
            McvFl: mcv,
            EgfrMlMinPer173M2: latestEgfr);

        CalculationOutcome<GlycemicAssessmentResult> outcome = GlycemicAssessmentCalculator.EvaluateGlycemicStatus(input);
        if (outcome.IsSuccess && outcome.Value is { } res)
        {
            ledger.RecordCalculation(
                outcome.CalculationProvenanceId,
                string.Create(CultureInfo.InvariantCulture, $"GlycemicAssessment(Stratum={res.Stratum}, HbA1c={res.HbA1cNgspPercent}%, IFCC={res.HbA1cIfccMmolMol} mmol/mol, eAG={res.EstimatedAvgGlucoseMmolL} mmol/L, Discordance={res.IsHbA1cDiscordanceSuspected})"));
            sb.AppendLine(CultureInfo.InvariantCulture, $"- GlycemicAssessment [{outcome.CalculationProvenanceId}]: Stratum={res.Stratum}, FPG={res.FastingGlucoseMmolL} mmol/L ({res.FastingGlucoseMgDl} mg/dL), HbA1c={res.HbA1cNgspPercent}% ({res.HbA1cIfccMmolMol} mmol/mol), eAG={res.EstimatedAvgGlucoseMmolL} mmol/L ({res.EstimatedAvgGlucoseMgDl} mg/dL), DiscordanceSuspected={res.IsHbA1cDiscordanceSuspected} [{string.Join(", ", res.DiscordanceReasons)}], Flags=[{string.Join(", ", res.PhenotypeAndSafetyFlags)}]");
        }
    }

    private static void AppendDiabetologistKdigoCalc(
        StringBuilder sb,
        decimal? latestEgfr,
        decimal? uacr,
        IReadOnlyList<LabObservationRecord> labs,
        ClinicalTurnLedger ledger)
    {
        if (!latestEgfr.HasValue)
        {
            return;
        }

        LabObservationRecord? uacrObs = FindLatestLabObservation(labs, "14959-1", "9318-7", "13705-9");
        string uacrUnit = uacrObs?.CanonicalUcumUnit?.Value ?? uacrObs?.RawUnit ?? "mg/g";
        CalculationOutcome<KdigoCardiorenalRiskResult> kdigo = GlycemicAssessmentCalculator.StageKdigoCardiorenalRisk(latestEgfr.Value, uacr, uacrUnit);
        if (kdigo.IsSuccess && kdigo.Value is { } kr)
        {
            ledger.RecordCalculation(
                kdigo.CalculationProvenanceId,
                string.Create(CultureInfo.InvariantCulture, $"KdigoCardiorenal(Stage={kr.GfrCategory}/{kr.AlbuminuriaCategory}, Risk={kr.RiskCategory})"));
            sb.AppendLine(CultureInfo.InvariantCulture, $"- CardiorenalStaging [{kdigo.CalculationProvenanceId}]: {kr.GfrCategory}/{kr.AlbuminuriaCategory} ({kr.RiskCategory}), eGFR={kr.EgfrMlMinPer173M2}, NephrologyReferralIndicated={kr.NephrologyReferralIndicated}");
        }
    }

    private static async Task<string> BuildNutritionistDossierAsync(
        IPatientClinicalScope scope,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        IReadOnlyList<AnthropometricEntry> anthro,
        decimal? latestEgfr,
        DateTimeOffset nowUtc,
        string rawUserMessage,
        ClinicalTurnLedger ledger,
        LlmPromptPiiScrubber piiScrubber,
        IReadOnlySet<string> knownNames,
        CancellationToken ct)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("[SpecialtyClinicalDossier: Clinical Nutritionist — Academy NCP / ADIME]");

        NutritionTrainingLoadSummaryDto trainingLoad = await scope.GetTrainingLoadSummaryAsync(28, nowUtc, ct).ConfigureAwait(false);
        IReadOnlyList<MedicationPlanRecord> v2Plans = await scope.QueryMedicationPlansAsync(null, null, activeInWindowOnly: true, ct).ConfigureAwait(false);
        string trainingProv = $"calc-trload-{trainingLoad.CompletedSessionCount.ToString(CultureInfo.InvariantCulture)}-{trainingLoad.LookbackDays.ToString(CultureInfo.InvariantCulture)}";
        ledger.RecordCalculation(trainingProv, string.Create(CultureInfo.InvariantCulture, $"TrainingLoadForNutrition(Sessions28d={trainingLoad.CompletedSessionCount}, FreqPerWk={trainingLoad.SessionsPerWeek}, TonnageKg={trainingLoad.TotalTonnageKg})"));
        sb.AppendLine(CultureInfo.InvariantCulture, $"- TrainingLoad [{trainingProv}]: SessionsPerWeek={trainingLoad.SessionsPerWeek}, CompletedSessions28d={trainingLoad.CompletedSessionCount}, AvgMinutes={trainingLoad.AverageSessionDurationMinutes}, TotalTonnageKg={trainingLoad.TotalTonnageKg}, Goal={trainingLoad.ActiveGoalType}");

        AnthropometricEntry? latestAnthro = anthro.OrderByDescending(static a => a.MeasuredAtUtc).FirstOrDefault();
        AppendNutritionBaselineCalculations(sb, profile, currentAge, labs, meds, v2Plans, anthro, latestAnthro, latestEgfr, trainingLoad, nowUtc, rawUserMessage, ledger);

        if (profile.KnownAllergies.Count > 0)
        {
            sb.AppendLine("- FoodAndDrugAllergies: " + string.Join(", ", profile.KnownAllergies.Select(a => piiScrubber.Scrub(a, knownNames))));
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendNutritionBaselineCalculations(
        StringBuilder sb,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        IReadOnlyList<MedicationPlanRecord> v2Plans,
        IReadOnlyList<AnthropometricEntry> anthro,
        AnthropometricEntry? latestAnthro,
        decimal? latestEgfr,
        NutritionTrainingLoadSummaryDto trainingLoad,
        DateTimeOffset nowUtc,
        string rawUserMessage,
        ClinicalTurnLedger ledger)
    {
        decimal? serumK = FindLatestLabNumeric(labs, "2823-3");
        decimal? po4 = FindLatestLabNumeric(labs, "2777-1");
        decimal? mg = FindLatestLabNumeric(labs, "19123-9");
        decimal? ferritin = FindLatestLabNumeric(labs, "2276-4");
        decimal? crp = FindLatestLabNumeric(labs, "1988-5", "30522-7");
        (decimal? loss30d, decimal? loss180d) = ComputeRecentWeightLossPercentages(anthro, nowUtc);

        CalculationOutcome<NutritionRedFlagAssessment> redFlags = NutritionCalculators.EvaluateNutritionRedFlags(
            new NutritionRedFlagInput(currentAge, latestAnthro?.WeightKg, latestAnthro?.HeightCm, loss30d, loss180d, SerumPhosphateMmolL: po4, SerumPotassiumMmolL: serumK, SerumMagnesiumMmolL: mg, UserTurnText: rawUserMessage));
        ledger.RecordCalculation(redFlags.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"NutritionRedFlags(DeficitBlocked={redFlags.Value?.AutonomousCaloricDeficitBlocked}, Refeeding={redFlags.Value?.IsRefeedingSyndromeRisk})"));
        sb.AppendLine(CultureInfo.InvariantCulture, $"- SafetyScreen [{redFlags.CalculationProvenanceId}]: DeficitBlocked={redFlags.Value?.AutonomousCaloricDeficitBlocked}, Triggers=[{string.Join(", ", redFlags.Value?.TriggerCodes ?? [])}]");

        CalculationOutcome<DrugNutrientEvaluationResult> drugNutr = NutritionCalculators.EvaluateDrugNutrientInteractions(
            new DrugNutrientEvaluationInput(meds, v2Plans, null, serumK, latestEgfr));
        ledger.RecordCalculation(drugNutr.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"DrugNutrientInteractions(Count={drugNutr.Value?.Interactions.Count ?? 0})"));
        if (drugNutr.Value is { Interactions.Count: > 0 } dni)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- DrugNutrientInteractions [{drugNutr.CalculationProvenanceId}]: {string.Join("; ", dni.Interactions.Select(static i => $"{i.RuleCode}({i.MatchedMedicationName})"))}");
        }

        CalculationOutcome<MicronutrientSafetyResult> micro = NutritionCalculators.EvaluateMicronutrientAndSupplementSafety(
            new MicronutrientSafetyInput(currentAge, [], FerritinUgPerL: ferritin, CrpMgPerL: crp));
        ledger.RecordCalculation(micro.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"MicronutrientLabScreen(FerritinMasked={micro.Value?.FerritinMaskedByAcutePhaseCrp})"));

        AppendNutritionEnergyAndMacrosIfAnthropometricsPresent(sb, profile, currentAge, labs, meds, v2Plans, latestAnthro, latestEgfr, trainingLoad, redFlags.Value, ledger);
    }

    private static void AppendNutritionEnergyAndMacrosIfAnthropometricsPresent(
        StringBuilder sb,
        PatientProfile profile,
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        IReadOnlyList<MedicationPlanRecord> v2Plans,
        AnthropometricEntry? latestAnthro,
        decimal? latestEgfr,
        NutritionTrainingLoadSummaryDto trainingLoad,
        NutritionRedFlagAssessment? redFlagVal,
        ClinicalTurnLedger ledger)
    {
        if (latestAnthro is not { WeightKg: > 0m, HeightCm: > 0m })
        {
            sb.AppendLine("- EnergyAndMacros: Weight/Height not yet recorded; request or call anthropometrics before prescribing exact kcal/g targets.");
            return;
        }

        PhysicalActivityLevel pal = ResolvePalFromSessionsPerWeek(trainingLoad.SessionsPerWeek);

        CalculationOutcome<EnergyRequirementResult> energy = NutritionCalculators.ComputeEnergyRequirements(
            new NutritionEnergyInput(
                currentAge,
                profile.SexAtBirth,
                latestAnthro.WeightKg.Value,
                latestAnthro.HeightCm.Value,
                PalCategory: pal,
                PalIncludesStructuredTraining: true,
                HasMalnutritionRefeedingOrEatingDisorderFlag: redFlagVal?.AutonomousCaloricDeficitBlocked ?? false));
        if (!energy.IsSuccess || energy.Value is null)
        {
            return;
        }

        ledger.RecordCalculation(energy.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"NutritionEnergy({energy.Value.EquationUsed}: REE={energy.Value.RestingEnergyExpenditureKcal} kcal, TEE={energy.Value.TotalEnergyExpenditureKcal} kcal)"));

        bool elevatedLipids = labs.Any(static o => o.LoincCode?.Value is "13457-7" or "2089-1" or "1884-6" && o.EvaluatedAbnormalFlag is LabAbnormalityClassification.High or LabAbnormalityClassification.CriticalPanicHigh);
        bool hasHtn = latestAnthro.SystolicBpMmHg is >= 130 || latestAnthro.DiastolicBpMmHg is >= 80;
        CalculationOutcome<MacronutrientEnvelopeResult> macros = NutritionCalculators.ComputeMacronutrientEnvelope(
            new MacronutrientCalculationInput(
                currentAge,
                latestAnthro.WeightKg.Value,
                latestAnthro.HeightCm.Value,
                energy.Value.RecommendedTargetKcalPerDay,
                EgfrMlMinPer173M2: latestEgfr,
                ActiveResistanceTraining: trainingLoad.CompletedSessionCount > 0 || trainingLoad.ActiveGoalType is not null,
                ActiveGlp1RaTherapy: HasActiveGlp1Therapy(meds, v2Plans),
                HasElevatedAtherogenicLipids: elevatedLipids,
                HasHypertensionOrCkd: hasHtn || latestEgfr is < 60m));
        if (macros.IsSuccess && macros.Value is { } m)
        {
            ledger.RecordCalculation(macros.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"NutritionMacros({m.PrimaryProteinGuideline}: Protein={m.ProteinMinGramsPerDay}-{m.ProteinMaxGramsPerDay} g/d, Fiber={m.DietaryFiberTargetGramsPerDay} g/d, Conflict={m.ConflictRequiresClinicianReview})"));
            sb.AppendLine(CultureInfo.InvariantCulture, $"- BaselineEnergyAndMacros [{energy.CalculationProvenanceId}, {macros.CalculationProvenanceId}]: REE={energy.Value.RestingEnergyExpenditureKcal} kcal ({energy.Value.EquationUsed}), TEE={energy.Value.TotalEnergyExpenditureKcal} kcal, Guideline={m.PrimaryProteinGuideline}, Protein={m.ProteinMinGramsPerKgPerDay}-{m.ProteinMaxGramsPerKgPerDay} g/kg/d ({m.ProteinMinGramsPerDay}-{m.ProteinMaxGramsPerDay} g/d), Fiber={m.DietaryFiberTargetGramsPerDay} g/d, MaxSatFat={m.MaxSaturatedFatPercentKcal}%, MaxSodium={m.MaxSodiumMgPerDay} mg/d, Conflict={m.ConflictRequiresClinicianReview}");
        }
    }

    private static PhysicalActivityLevel ResolvePalFromSessionsPerWeek(decimal sessionsPerWeek) =>
        sessionsPerWeek switch
        {
            >= 4m => PhysicalActivityLevel.ModeratelyActive,
            >= 1.5m => PhysicalActivityLevel.LightlyActive,
            _ => PhysicalActivityLevel.Sedentary,
        };

    private static string BuildGeneralPhysicianCoordinatorDossier(
        ExactClinicalAge currentAge,
        IReadOnlyList<LabObservationRecord> labs,
        IReadOnlyList<MedicationRegimenRecord> meds,
        IReadOnlyList<AnthropometricEntry> anthro,
        decimal? latestEgfr,
        ClinicalTurnLedger ledger)
    {
        var sb = new StringBuilder(512);
        sb.AppendLine("[SpecialtyClinicalDossier: General Physician — Primary-Care Multi-System Coordinator]");

        var referralSignals = new List<string>();
        LabObservationRecord? fpgObs = FindLatestLabObservation(labs, "1558-6", "2345-7");
        LabObservationRecord? a1cObs = FindLatestLabObservation(labs, "4548-4", "59261-8");
        if (fpgObs is not null || a1cObs is not null)
        {
            CalculationOutcome<GlycemicAssessmentResult> gly = GlycemicAssessmentCalculator.EvaluateGlycemicStatus(
                new GlycemicAssessmentInput(
                    currentAge,
                    fpgObs?.NumericValueCanonical ?? fpgObs?.NumericValueRaw,
                    fpgObs?.CanonicalUcumUnit?.Value ?? fpgObs?.RawUnit ?? "mmol/L",
                    a1cObs?.NumericValueCanonical ?? a1cObs?.NumericValueRaw,
                    a1cObs?.CanonicalUcumUnit?.Value ?? a1cObs?.RawUnit ?? "%",
                    EgfrMlMinPer173M2: latestEgfr));
            if (gly.IsSuccess && gly.Value is { } gr)
            {
                ledger.RecordCalculation(gly.CalculationProvenanceId, string.Create(CultureInfo.InvariantCulture, $"PrimaryCareGlycemicScreen(Stratum={gr.Stratum}, HbA1c={gr.HbA1cNgspPercent}%)"));
                if (gr.Stratum is GlycemicStratum.DiabetesRange or GlycemicStratum.SevereHyperglycemiaOrCrisisRisk or GlycemicStratum.Prediabetes || gr.IsHbA1cDiscordanceSuspected)
                {
                    referralSignals.Add($"diabetologist(Stratum={gr.Stratum}, Prov={gly.CalculationProvenanceId})");
                }
            }
        }

        if (latestEgfr is < 45m)
        {
            referralSignals.Add($"nephrologist(eGFR={latestEgfr.Value.ToString("0.0", CultureInfo.InvariantCulture)})");
        }

        AnthropometricEntry? latestAnthro = anthro.OrderByDescending(static a => a.MeasuredAtUtc).FirstOrDefault();
        if (latestAnthro?.BmiKgPerM2 is >= 27m or < 18.5m || latestEgfr is < 60m)
        {
            referralSignals.Add("nutritionist(MNT_Anthropometric_Or_Renal_Indication)");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"- AbnormalLabCount: {labs.Count(static l => l.EvaluatedAbnormalFlag != LabAbnormalityClassification.Normal)} of {labs.Count}; ActiveMedications: {meds.Count(static m => m.ActiveUntilUtc is null)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- SubspecialtyReferralScreeningSignals: {(referralSignals.Count > 0 ? string.Join(", ", referralSignals) : "none_flagged_automatically")}");
        return sb.ToString().TrimEnd();
    }
}
