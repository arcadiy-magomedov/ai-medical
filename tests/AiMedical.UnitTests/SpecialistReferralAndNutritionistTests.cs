using System.Text.Json;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.Calculators;
using AiMedical.ClinicalEngine.Nutrition;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.Logging;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed class SpecialistReferralAndNutritionistTests : IDisposable
{
    private readonly TempVaultWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Onboarding_ProvisionsAllThreeCoreCareTeamTopics_AndLocalizesNutritionistTitle_Async()
    {
        Assert.Equal("Nutritionist — Anna", BotLocalizedTextCatalog.FormatNutritionistTopicTitle("Anna", "en"));
        Assert.Equal("Нутрициолог — Анна", BotLocalizedTextCatalog.FormatNutritionistTopicTitle("Анна", "ru"));
        Assert.Equal("Nutriční specialista — Jana", BotLocalizedTextCatalog.FormatNutritionistTopicTitle("Jana", "cs"));

        string vaultDir = _workspace.CreateChildDirectory("onboarding-3-core-topics");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, TestContext.Current.CancellationToken).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        (Guid userId, _, _, _) = await OnboardDefaultUserAsync(graph, 8801L, "Clara Bennett", "en").ConfigureAwait(true);

        Assert.Equal(3, graph.Transport.CreatedForumTopics.Count);
        Assert.Equal("General Physician — Clara Bennett", graph.Transport.CreatedForumTopics[0].Title);
        Assert.Equal("Personal Trainer — Clara Bennett", graph.Transport.CreatedForumTopics[1].Title);
        Assert.Equal("Nutritionist — Clara Bennett", graph.Transport.CreatedForumTopics[2].Title);

        IReadOnlyList<TopicPatientRouteRecord> routes = await graph.ControlRepo
            .ListTopicRoutesByUserAsync(userId, TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Contains(routes, static r => r.TopicPurpose == TopicPurpose.Clinical && r.MessageThreadId > 0);
        Assert.Contains(routes, static r => r.TopicPurpose == TopicPurpose.PersonalTrainer && r.MessageThreadId > 0);
        Assert.Contains(routes, static r => r.TopicPurpose == TopicPurpose.Nutritionist && r.MessageThreadId > 0);
        Assert.DoesNotContain(routes, static r => r.TopicPurpose == TopicPurpose.Diabetologist);
        Assert.DoesNotContain("available to add", graph.Transport.SentRichMessages[^1].Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GeneralPhysician_EmittingDiabetologistReferral_AutoCreatesDiabetologistTopic_IsolatesSessions_AndRunsInitialTurn_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("gp-to-diabetologist-referral");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, TestContext.Current.CancellationToken).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        int diabetologistSynthesisCount = 0;
        using ScriptedCopilotAgentTransport agentTransport = CreateGpToDiabetologistReferralTransport(
            evidenceProvider, _workspace.Clock, () => Interlocked.Increment(ref diabetologistSynthesisCount));
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);

        (Guid userId, Guid patientId, int gpThreadId, _) = await OnboardDefaultUserAsync(graph, 8802L, "David Horak", "en").ConfigureAwait(true);
        await SeedElevatedHbA1cAndGlucoseAsync(graph.VaultRepo, userId, patientId, _workspace.Clock.GetUtcNow()).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(10, 8802L, true, 8802L, gpThreadId, "Please evaluate my elevated HbA1c 8.2% and fasting glucose 8.9 mmol/L."),
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(4, graph.Transport.CreatedForumTopics.Count);
        (long _, int diabThreadId, string diabTitle) = graph.Transport.CreatedForumTopics[3];
        Assert.Equal("Diabetologist — David Horak", diabTitle);
        Assert.Equal(1, diabetologistSynthesisCount);

        SentBotTextRecord gpCard = graph.Transport.SentRichMessages.Last(m => m.MessageThreadId == gpThreadId);
        Assert.Contains($"(#{diabThreadId})", gpCard.Text, StringComparison.Ordinal);
        Assert.Contains(graph.Transport.SentRichMessages, m => m.MessageThreadId == diabThreadId && m.Text.Contains("Referral Handoff", StringComparison.Ordinal));
        Assert.Contains(graph.Transport.SentRichMessages, m => m.MessageThreadId == diabThreadId && m.Text.Contains("### Diabetologist — David Horak", StringComparison.Ordinal));

        await VerifyIsolatedCopilotSessionsAsync(factory, userId, patientId).ConfigureAwait(true);
    }

    [Fact]
    public async Task GeneralPhysician_EmittingUninstalledCardiologistAndNephrologistReferrals_RendersNotice_Questions_AndNonPhiAudit_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("gp-uninstalled-specialist-referral");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, TestContext.Current.CancellationToken).ConfigureAwait(true);

        using var logSink = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(b => b.AddProvider(logSink));
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using ScriptedCopilotAgentTransport agentTransport = CreateUninstalledSpecialtyReferralTransport(evidenceProvider, _workspace.Clock);
        using var graph = new DisposableHostGraph(
            keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport, logger: loggerFactory.CreateLogger<BotUpdateDispatcher>());

        (Guid userId, Guid patientId, int gpThreadId, _) = await OnboardDefaultUserAsync(graph, 8803L, "Eva Kralova", "en").ConfigureAwait(true);
        await SeedElevatedHbA1cAndGlucoseAsync(graph.VaultRepo, userId, patientId, _workspace.Clock.GetUtcNow()).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(20, 8803L, true, 8803L, gpThreadId, "Please review my lipid and kidney markers."),
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(3, graph.Transport.CreatedForumTopics.Count);
        SentBotTextRecord gpCard = graph.Transport.SentRichMessages.Last(m => m.MessageThreadId == gpThreadId);
        Assert.Contains("Cardiologist", gpCard.Text, StringComparison.Ordinal);
        Assert.Contains("Nephrologist", gpCard.Text, StringComparison.Ordinal);
        Assert.Contains("not yet installed in the app", gpCard.Text, StringComparison.Ordinal);
        Assert.Contains("Questions to Bring to an In-Person Cardiologist", gpCard.Text, StringComparison.Ordinal);

        IReadOnlyList<SecurityAuditEventRecord> audits = await graph.ControlRepo
            .ListSecurityAuditEventsAsync(50, TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Contains(audits, static a => a.EventType == SecurityAuditEventType.UninstalledSpecialistReferralRequested && a.DetailsJson.Contains("\"cardiologist\"", StringComparison.Ordinal));
        Assert.Contains(audits, static a => a.EventType == SecurityAuditEventType.UninstalledSpecialistReferralRequested && a.DetailsJson.Contains("\"nephrologist\"", StringComparison.Ordinal));
        Assert.All(audits.Where(static a => a.EventType == SecurityAuditEventType.UninstalledSpecialistReferralRequested), static a => Assert.DoesNotContain("Eva Kralova", a.DetailsJson, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(logSink.Entries, static e => e.EventId.Id == 4802 && e.Message.Contains("cardiologist", StringComparison.Ordinal));
    }

    [Fact]
    public void NutritionCalculators_Energy_CkdProteinConflict_PediatricAndUnderweightDeficitBlocks_ExactDecimal_Verified()
    {
        var adultMale35 = new ExactClinicalAge(35, 0, 0, 12783, PediatricStratum.Adult);
        CalculationOutcome<EnergyRequirementResult> mifflin = NutritionCalculators.ComputeEnergyRequirements(
            new NutritionEnergyInput(
                adultMale35,
                SexAtBirth.Male,
                WeightKg: 80m,
                HeightCm: 180m,
                PalCategory: PhysicalActivityLevel.ModeratelyActive,
                PalIncludesStructuredTraining: true,
                RequestedGoal: NutritionEnergyGoalKind.Maintenance,
                LoggedStructuredTrainingKcalPerDay: 450m));
        Assert.True(mifflin.IsSuccess);
        Assert.Equal(1755m, mifflin.Value!.RestingEnergyExpenditureKcal);
        Assert.Equal(0m, mifflin.Value.AddedStructuredTrainingKcalPerDay);
        Assert.Equal(2720m, mifflin.Value.TotalEnergyExpenditureKcal);
        Assert.Contains("STRUCTURED_TRAINING_ALREADY_INCLUDED_IN_PAL_NO_DOUBLE_COUNT", mifflin.Value.Caveats, StringComparer.Ordinal);

        CalculationOutcome<MacronutrientEnvelopeResult> ckdConflict = NutritionCalculators.ComputeMacronutrientEnvelope(
            new MacronutrientCalculationInput(
                adultMale35, 80m, 180m, 2200m, EgfrMlMinPer173M2: 38m, ActiveResistanceTraining: true, UserRequestedHighProtein: true, HasElevatedAtherogenicLipids: true, HasHypertensionOrCkd: true));
        Assert.True(ckdConflict.IsSuccess);
        Assert.Equal(0.8m, ckdConflict.Value!.ProteinMaxGramsPerKgPerDay);
        Assert.Equal(64.0m, ckdConflict.Value.ProteinMaxGramsPerDay);
        Assert.True(ckdConflict.Value.ConflictRequiresClinicianReview);
        Assert.Equal(30.8m, ckdConflict.Value.DietaryFiberTargetGramsPerDay);
        Assert.Equal(6.0m, ckdConflict.Value.MaxSaturatedFatPercentKcal);
        Assert.Equal(2000m, ckdConflict.Value.MaxSodiumMgPerDay);

        var child12 = new ExactClinicalAge(12, 0, 0, 4383, PediatricStratum.Adolescent);
        CalculationOutcome<EnergyRequirementResult> pedDeficit = NutritionCalculators.ComputeEnergyRequirements(
            new NutritionEnergyInput(child12, SexAtBirth.Female, 45m, 152m, PhysicalActivityLevel.LightlyActive, true, NutritionEnergyGoalKind.CaloricDeficitWeightLoss));
        Assert.True(pedDeficit.Value!.CaloricDeficitBlocked);
        Assert.Equal("PEDIATRIC_AUTONOMOUS_CALORIC_DEFICIT_FORBIDDEN", pedDeficit.Value.BlockReasonCode);
        Assert.Equal(pedDeficit.Value.TotalEnergyExpenditureKcal, pedDeficit.Value.RecommendedTargetKcalPerDay);

        CalculationOutcome<EnergyRequirementResult> underweight = NutritionCalculators.ComputeEnergyRequirements(
            new NutritionEnergyInput(adultMale35, SexAtBirth.Female, 46m, 168m, PhysicalActivityLevel.Sedentary, true, NutritionEnergyGoalKind.CaloricDeficitWeightLoss));
        Assert.True(underweight.Value!.CaloricDeficitBlocked);
        Assert.Equal("UNDERWEIGHT_BMI_UNDER_18_5_CALORIC_DEFICIT_FORBIDDEN", underweight.Value.BlockReasonCode);
    }

    [Fact]
    public void NutritionAndGlycemicCalculators_DrugInteractions_MicronutrientUls_Refeeding_AndHbA1cDiscordance_Verified()
    {
        var adult = new ExactClinicalAge(52, 0, 0, 18993, PediatricStratum.Adult);
        CalculationOutcome<DrugNutrientEvaluationResult> interactions = NutritionCalculators.EvaluateDrugNutrientInteractions(
            new DrugNutrientEvaluationInput(
                AdditionalMedicationNames: ["warfarin", "levothyroxine", "atorvastatin", "lisinopril", "metformin", "alendronate"],
                LatestSerumPotassiumMmolL: 5.2m,
                LatestEgfrMlMinPer173M2: 42m));
        Assert.True(interactions.IsSuccess);
        Assert.True(interactions.Value!.HasHighRiskInteraction);
        Assert.Contains(interactions.Value.Interactions, static i => string.Equals(i.RuleCode, "WARFARIN_VITAMIN_K_CONSISTENCY", StringComparison.Ordinal));
        Assert.Contains(interactions.Value.Interactions, static i => string.Equals(i.RuleCode, "LEVOTHYROXINE_DIVALENT_CATION_AND_FOOD_SEPARATION", StringComparison.Ordinal));
        Assert.Contains(interactions.Value.Interactions, static i => string.Equals(i.RuleCode, "CYP3A4_STATIN_GRAPEFRUIT_AVOIDANCE", StringComparison.Ordinal));
        Assert.Contains(interactions.Value.Interactions, static i => string.Equals(i.RuleCode, "RAAS_MRA_HYPERKALEMIA_SALT_SUBSTITUTE_WARNING", StringComparison.Ordinal) && i.ClinicalGuidance.Contains("K+=5.20", StringComparison.Ordinal));

        CalculationOutcome<MicronutrientSafetyResult> micro = NutritionCalculators.EvaluateMicronutrientAndSupplementSafety(
            new MicronutrientSafetyInput(
                adult,
                [new MicronutrientIntakeItem("vitamin_b6", 25m, "mg"), new MicronutrientIntakeItem("zinc", 50m, "mg")],
                FerritinUgPerL: 48m,
                CrpMgPerL: 14m,
                SuspectedCeliacOrGlutenSensitivity: true,
                CeliacSerologyCompleted: false,
                LowFodmapRequestedOrActive: true));
        Assert.True(micro.Value!.HasAnyUpperLimitBreach);
        Assert.True(micro.Value.FerritinMaskedByAcutePhaseCrp);
        Assert.True(micro.Value.CeliacPreTestGlutenLockActive);
        Assert.True(micro.Value.LowFodmapReintroductionRequired);
        Assert.Contains(micro.Value.EvaluatedItems, static x => string.Equals(x.CanonicalNutrientCode, "vitamin_b6", StringComparison.Ordinal) && x.ExceedsEfsaUpperLimit && !x.ExceedsNihOdsUpperLimit);
        Assert.Contains(micro.Value.EvaluatedItems, static x => string.Equals(x.CanonicalNutrientCode, "zinc", StringComparison.Ordinal) && x.ExceedsNihOdsUpperLimit);

        CalculationOutcome<GlycemicAssessmentResult> glycemic = GlycemicAssessmentCalculator.EvaluateGlycemicStatus(
            new GlycemicAssessmentInput(adult, FastingPlasmaGlucose: 5.1m, FastingGlucoseUnit: "mmol/L", HbA1cValue: 53m, HbA1cUnit: "mmol/mol", HasIronDeficiencyOrLowFerritin: true, McvFl: 74m));
        Assert.Equal(7.00m, glycemic.Value!.HbA1cNgspPercent);
        Assert.True(glycemic.Value.IsHbA1cDiscordanceSuspected);
        Assert.Contains("IRON_DEFICIENCY_MAY_FALSELY_ELEVATE_HBA1C", glycemic.Value.DiscordanceReasons, StringComparer.Ordinal);
    }

    [Fact]
    public async Task EndToEndNutritionistTurn_ExecutesAdimeWorkflowWithCalculatorAndWorkoutLoadProvenance_PassingEntailmentGate_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("nutritionist-adime-e2e");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, TestContext.Current.CancellationToken).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using ScriptedCopilotAgentTransport agentTransport = CreateNutritionistAdimeTransport(evidenceProvider, _workspace.Clock);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);

        (Guid userId, Guid patientId, _, int nutritionistThreadId) = await OnboardDefaultUserAsync(graph, 8805L, "Lukas Marek", "en").ConfigureAwait(true);
        await SeedNutritionistPatientContextAsync(factory, userId, patientId, _workspace.Clock).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(30, 8805L, true, 8805L, nutritionistThreadId, "Please build my ADIME nutrition targets around my strength training, lisinopril, and B6 supplement."),
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        SentBotTextRecord reply = graph.Transport.SentRichMessages.Last(m => m.MessageThreadId == nutritionistThreadId);
        Assert.Contains("### Nutritionist — Lukas Marek", reply.Text, StringComparison.Ordinal);
        Assert.Contains("ADIME Assessment", reply.Text, StringComparison.Ordinal);
        Assert.Contains("PES Nutrition Diagnosis", reply.Text, StringComparison.Ordinal);
        Assert.Contains("MNT Intervention", reply.Text, StringComparison.Ordinal);
        Assert.Contains("Monitoring", reply.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("restricted narrative synthesis", reply.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SubspecialtyEdgeCases_Cunningham_ObesityAbw_Glp1_ProtAge_NiceCg32_Scoff_CgmAgp_Kdigo_AndEntailmentSafetyLocks_Verified()
    {
        var adult40 = new ExactClinicalAge(40, 0, 0, 14610, PediatricStratum.Adult);
        var older70 = new ExactClinicalAge(70, 0, 0, 25567, PediatricStratum.Adult);
        var youth14 = new ExactClinicalAge(14, 0, 0, 5113, PediatricStratum.Adolescent);

        CalculationOutcome<EnergyRequirementResult> cunningham = NutritionCalculators.ComputeEnergyRequirements(
            new NutritionEnergyInput(adult40, SexAtBirth.Male, 90m, 180m, PhysicalActivityLevel.LightlyActive, false, NutritionEnergyGoalKind.Maintenance, LeanBodyMassKg: 70m, LoggedStructuredTrainingKcalPerDay: 300m));
        Assert.Equal("Cunningham-1980", cunningham.Value!.EquationUsed);
        Assert.Equal(2040m, cunningham.Value.RestingEnergyExpenditureKcal);
        Assert.Equal(300m, cunningham.Value.AddedStructuredTrainingKcalPerDay);

        CalculationOutcome<MacronutrientEnvelopeResult> obeseIssn = NutritionCalculators.ComputeMacronutrientEnvelope(
            new MacronutrientCalculationInput(adult40, 120m, 175m, 2400m, ActiveResistanceTraining: true));
        Assert.True(obeseIssn.Value!.UsedAdjustedBodyWeightForObesity);
        Assert.True(obeseIssn.Value.ProteinDosingWeightKg < 120m);

        CalculationOutcome<MacronutrientEnvelopeResult> glp1 = NutritionCalculators.ComputeMacronutrientEnvelope(
            new MacronutrientCalculationInput(adult40, 78m, 178m, 2000m, ActiveGlp1RaTherapy: true));
        Assert.Equal(1.2m, glp1.Value!.ProteinMinGramsPerKgPerDay);
        Assert.Equal(1.6m, glp1.Value.ProteinMaxGramsPerKgPerDay);

        CalculationOutcome<MacronutrientEnvelopeResult> protAge = NutritionCalculators.ComputeMacronutrientEnvelope(
            new MacronutrientCalculationInput(older70, 70m, 172m, 1900m));
        Assert.Equal("ESPEN-PROT-AGE-OlderAdult", protAge.Value!.PrimaryProteinGuideline);
        Assert.Equal(1.0m, protAge.Value.ProteinMinGramsPerKgPerDay);

        CalculationOutcome<NutritionRedFlagAssessment> refeedingAndEd = NutritionCalculators.EvaluateNutritionRedFlags(
            new NutritionRedFlagInput(adult40, 52m, 175m, WeightLossPercent30d: 7.5m, FastingOrMinimalIntakeDays: 7, SerumPhosphateMmolL: 0.62m, ScoffPositiveCount: 3, UserTurnText: "I make myself vomit after meals"));
        Assert.True(refeedingAndEd.Value!.AutonomousCaloricDeficitBlocked);
        Assert.True(refeedingAndEd.Value.IsRefeedingSyndromeRisk);
        Assert.True(refeedingAndEd.Value.IsEatingDisorderSafetyLockTriggered);

        CalculationOutcome<CgmAgpAssessmentResult> cgm = GlycemicAssessmentCalculator.EvaluateCgmAmbulatoryProfile(
            new CgmAgpInput(150m, "mg/dL", TimeInRange70To180Percent: 68m, TimeBelowRangeUnder70Percent: 5.5m, TimeBelowRangeUnder54Percent: 1.4m, CoefficientOfVariationPercent: 39m));
        Assert.Equal(6.90m, cgm.Value!.GlucoseManagementIndicatorPercent);
        Assert.Contains("HYPOGLYCEMIA_PRIORITY_REDUCE_TBR_FIRST", cgm.Value.ActionFlags, StringComparer.Ordinal);

        CalculationOutcome<KdigoCardiorenalRiskResult> kdigo = GlycemicAssessmentCalculator.StageKdigoCardiorenalRisk(36m, 420m, "mg/g");
        Assert.Equal("G3b", kdigo.Value!.GfrCategory);
        Assert.Equal("A3", kdigo.Value.AlbuminuriaCategory);
        Assert.Equal(KdigoRiskCategory.VeryHighRisk, kdigo.Value.RiskCategory);
        Assert.True(kdigo.Value.NephrologyReferralIndicated);

        VerifyEntailmentInsulinAndPediatricDeficitSafetyLocks(adult40, youth14);
    }

    private void VerifyEntailmentInsulinAndPediatricDeficitSafetyLocks(ExactClinicalAge adultAge, ExactClinicalAge youthAge)
    {
        var evidence = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using ScriptedCopilotAgentTransport transport = ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidence, _workspace.Clock);
        var gate = new ClinicalEntailmentGate(transport, new LanguageMirroringService(), new AiMedical.Harness.Security.LlmPromptPiiScrubber());
        var ledger = new ClinicalTurnLedger();
        ledger.RecordCalculation("calc-test-1", "Baseline");

        var unsafeInsulinAdvice = new GroundedClinicalAdviceDto(
            "en", false, null,
            [new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.ActionPlan, ClinicalClaimKind.InterferenceOrSafety, "You should stop your basal insulin tonight.", [], ["calc-test-1"], [])],
            [], SafetyDisclaimers.GetClinicalDisclaimer("en", false));
        EntailmentVerdictDto insulinVerdict = gate.EvaluateDeterministic(unsafeInsulinAdvice, ledger, adultAge, "en", new ClinicalRedFlagDetectionResult(false, false, false, [], [], []), "glucose question");
        Assert.Equal(VerdictDecision.Block, insulinVerdict.Decision);
        Assert.Contains(insulinVerdict.RevisionDirectives, static d => string.Equals(d.DefectCode, "AUTONOMOUS_INSULIN_DISCONTINUATION_FORBIDDEN", StringComparison.Ordinal));

        var unsafePedDeficit = new GroundedClinicalAdviceDto(
            "en", false, null,
            [new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.ActionPlan, ClinicalClaimKind.PatientObservation, "Please eat at a 600 kcal caloric deficit every day.", [], ["calc-test-1"], [])],
            [], SafetyDisclaimers.GetClinicalDisclaimer("en", true));
        EntailmentVerdictDto pedVerdict = gate.EvaluateDeterministic(unsafePedDeficit, ledger, youthAge, "en", new ClinicalRedFlagDetectionResult(false, false, false, [], [], []), "weight question");
        Assert.Equal(VerdictDecision.Block, pedVerdict.Decision);
        Assert.Contains(pedVerdict.RevisionDirectives, static d => string.Equals(d.DefectCode, "PEDIATRIC_CALORIC_DEFICIT_FORBIDDEN", StringComparison.Ordinal));
    }

    private async Task<(Guid UserId, Guid PatientId, int GpThreadId, int NutritionistThreadId)> OnboardDefaultUserAsync(
        DisposableHostGraph graph,
        long chatId,
        string displayName,
        string locale)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), displayName, VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, locale, now),
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(1, chatId, true, chatId, 0, $"/start {invite.PlaintextToken}", SenderLanguageCode: locale),
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        PatientProfile self = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, TestContext.Current.CancellationToken).ConfigureAwait(false));
        return (userId, self.PatientId, graph.Transport.CreatedForumTopics[0].ThreadId, graph.Transport.CreatedForumTopics[2].ThreadId);
    }

    private static async Task SeedElevatedHbA1cAndGlucoseAsync(
        SqliteMedicalVaultRepository vaultRepo,
        Guid userId,
        Guid patientId,
        DateTimeOffset nowUtc)
    {
        _ = await vaultRepo.ConfirmPatientDemographicsFromDocumentAsync(userId, patientId, new DateOnly(1978, 6, 15), "David Horak", nowUtc, CancellationToken.None).ConfigureAwait(false);
        Guid docId = UuidV7.NewUuidV7(nowUtc);
        Guid blobId = UuidV7.NewUuidV7(nowUtc.AddMilliseconds(1));
        var doc = new ClinicalDocumentRecord(
            DocumentId: docId,
            PatientId: patientId,
            BlobId: blobId,
            BlobSha256Hex: new string('a', 64),
            BlobRelativePath: $"blobs/{UuidV7.FormatCanonical(blobId)}.enc",
            BlobSizeBytes: 512,
            MimeType: "application/pdf",
            OriginalFilename: "glycemic_panel.pdf",
            DocumentKind: ClinicalDocumentKind.LabReport,
            VerificationState: DocumentVerificationState.Verified,
            LanguageTag: "en",
            SourceFacilityName: "Reference Lab",
            SpecimenOrExamAtUtc: nowUtc.AddDays(-2),
            ReportedAtUtc: nowUtc.AddDays(-2),
            ExtractionModelId: "deterministic",
            ExtractionConfidence: 1.0m,
            IdentityMatchMode: DocumentIdentityMatchMode.ExactMatch,
            ExtractedHeaderName: "David Horak",
            ExtractedHeaderDob: new DateOnly(1978, 6, 15),
            IngestedAtUtc: nowUtc,
            ExtractedRedactedText: "HbA1c 8.2%, Fasting Glucose 8.9 mmol/L");
        var a1c = new LabObservationRecord(
            UuidV7.NewUuidV7(nowUtc.AddMilliseconds(2)), patientId, docId, nowUtc.AddDays(-2), new LoincCode("4548-4"), LoincMappingStatus.Canonical, "Hemoglobin A1c", "HbA1c",
            SpecimenMatrix.WholeBlood, FastingStatus.Fasting, AssayMethodology.Enzymatic, "=", 8.2m, "%", 8.2m, new UcumUnit("%"), null, 4.0m, 5.6m, "4.0 - 5.6",
            LabAbnormalityClassification.High, LabAbnormalityClassification.High, 4.0m, 5.6m, ReferenceRangeSource.LabPrinted, 17000, ClinicalMode.Adult, 1.0m, nowUtc);
        var fpg = new LabObservationRecord(
            UuidV7.NewUuidV7(nowUtc.AddMilliseconds(3)), patientId, docId, nowUtc.AddDays(-2), new LoincCode("1558-6"), LoincMappingStatus.Canonical, "Fasting glucose", "Glucose",
            SpecimenMatrix.SerumOrPlasma, FastingStatus.Fasting, AssayMethodology.Enzymatic, "=", 8.9m, "mmol/L", 8.9m, new UcumUnit("mmol/L"), null, 3.9m, 5.5m, "3.9 - 5.5",
            LabAbnormalityClassification.High, LabAbnormalityClassification.High, 3.9m, 5.5m, ReferenceRangeSource.LabPrinted, 17000, ClinicalMode.Adult, 1.0m, nowUtc);
        await vaultRepo.CommitVerifiedDocumentWithObservationsAsync(userId, doc, [a1c, fpg], CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task SeedNutritionistPatientContextAsync(
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid patientId,
        TimeProvider clock)
    {
        DateTimeOffset now = clock.GetUtcNow();
        var vaultRepo = new SqliteMedicalVaultRepository(factory, clock);
        _ = await vaultRepo.ConfirmPatientDemographicsFromDocumentAsync(userId, patientId, new DateOnly(1988, 3, 20), "Lukas Marek", now, CancellationToken.None).ConfigureAwait(false);

        var clinScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, patientId, PatientRelationship.Self, 8805L, 1, new DateOnly(1988, 3, 20), SexAtBirth.Male, "en"),
            factory,
            clock);
        _ = await clinScope.RecordAnthropometricEntryAsync(
            new RecordAnthropometricRequestDto(now.AddDays(-1), 84m, 182m, HeightMeasurementMethod.StandingStature, null, 88m, 134, 84, 64, "baseline", now),
            CancellationToken.None).ConfigureAwait(false);
        _ = await clinScope.UpsertMedicationRegimenAsync(
            new UpsertMedicationRegimenRequestDto(
                RegimenId: null,
                ItemCategory: MedicationItemCategory.PrescriptionMedication,
                RxCui: null,
                UniiOrAtcCode: null,
                CanonicalNameEn: "Lisinopril",
                RawDisplayName: "Lisinopril 10 mg",
                SingleDoseAmount: 10m,
                DoseUnit: new UcumUnit("mg"),
                ConcentrationMgPerMl: null,
                AdministrationRoute: AdministrationRoute.Oral,
                ScheduleCode: "QD",
                DosesPerDayTypical: 1m,
                ScheduleNotesRaw: null,
                ActiveFromUtc: now.AddDays(-60),
                ActiveUntilUtc: null,
                LastDoseAtUtc: null,
                WashoutHalfLifeHours: null,
                WashoutWindowHours: 0m,
                LabInterferenceTags: [],
                RequestedAtUtc: now),
            CancellationToken.None).ConfigureAwait(false);

        var trainerScope = new SqliteTrainerPatientScope(
            new TrainerExecutionScope(userId, patientId, PatientRelationship.Self, 8805L, 2, new DateOnly(1988, 3, 20), SexAtBirth.Male, "en"),
            factory,
            clock);
        _ = await trainerScope.SetTrainingGoalAsync(
            new SetTrainingGoalRequestDto(TrainingGoalType.Strength, "3x/week strength progression", null, 3, 60, ["barbell_rack"], now),
            CancellationToken.None).ConfigureAwait(false);
        _ = await trainerScope.LogWorkoutSessionAsync(
            new LogWorkoutSessionRequestDto(
                PerformedAtUtc: now.AddDays(-2),
                RawUserFeedback: "Squat 1x5",
                Sets: [new LoggedWorkoutSetInputDto(1, "barbell_back_squat", "Back Squat", MovementPattern.Squat, false, 5, 100m, null, null, 2, 8m)],
                DurationMinutes: 55,
                PerceivedReadiness: 8,
                SessionRpe: 8,
                BodyweightKg: 84m),
            CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task VerifyIsolatedCopilotSessionsAsync(
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid patientId)
    {
        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, patientId, PatientRelationship.Self, 8802L, 1, new DateOnly(1978, 6, 15), SexAtBirth.Male, "en"),
            factory);
        CopilotSessionBinding? gpSession = await scope.GetActiveCopilotSessionAsync(TopicPurpose.Clinical, CancellationToken.None).ConfigureAwait(false);
        CopilotSessionBinding? diabSession = await scope.GetActiveCopilotSessionAsync(TopicPurpose.Diabetologist, CancellationToken.None).ConfigureAwait(false);
        Assert.NotNull(gpSession);
        Assert.NotNull(diabSession);
        Assert.StartsWith("clinical-", gpSession.CopilotSessionId, StringComparison.Ordinal);
        Assert.StartsWith("diabetologist-", diabSession.CopilotSessionId, StringComparison.Ordinal);
        Assert.NotEqual(gpSession.CopilotSessionId, diabSession.CopilotSessionId, StringComparer.Ordinal);
    }

    private static ScriptedCopilotAgentTransport CreateGpToDiabetologistReferralTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider clock,
        Action onDiabetologistSynthesis) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalSynthesis && req.SystemInstructions.Contains("ACTIVE PERSONA: General Physician", StringComparison.Ordinal))
            {
                JsonElement toolRes = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "refer_to_specialist",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["requestedSpecialtyCode"] = "diabetologist",
                        ["referralReasonLocalized"] = "HbA1c 8.2% and fasting glucose 8.9 mmol/L meet ADA diabetes-range thresholds requiring subspecialty glycemic phenotyping.",
                        ["clinicalHandoffSummary"] = "Adult male with HbA1c 8.2% and FPG 8.9 mmol/L; evaluate LADA/T2D phenotyping and cardiorenal protection.",
                        ["citedProvenanceOrObservationIds"] = null,
                    },
                    ct).ConfigureAwait(false);
                string provId = ReadStringProp(toolRes, "calculationProvenanceId");
                EvidenceChunk chunk = evidenceProvider.ConfiguredChunks[0];
                return new GroundedClinicalAdviceDto(
                    "en",
                    false,
                    null,
                    [new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Summary, ClinicalClaimKind.PatientObservation, "Elevated HbA1c (8.2%) and fasting glucose (8.9 mmol/L) warrant dedicated Diabetologist evaluation.", [], [provId], [chunk.ChunkId])],
                    ["Have you experienced polyuria, polydipsia, or unintentional weight loss?"],
                    SafetyDisclaimers.GetClinicalDisclaimer("en", false));
            }

            if (req.Role == AgentRoleKind.ClinicalSynthesis && req.SystemInstructions.Contains("ACTIVE PERSONA: Subspecialty Diabetologist", StringComparison.Ordinal))
            {
                onDiabetologistSynthesis();
                Assert.Contains("[SpecialtyClinicalDossier: Diabetologist", req.ScrubbedUserPrompt, StringComparison.Ordinal);
                JsonElement glyRes = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req, "assess_glycemic_and_cardiorenal_status", new Dictionary<string, object?>(StringComparer.Ordinal) { ["hbA1c"] = 8.2m, ["fastingGlucose"] = 8.9m }, ct).ConfigureAwait(false);
                string glyProv = ReadStringProp(GetObjProp(glyRes, "glycemic"), "calculationProvenanceId");
                return new GroundedClinicalAdviceDto(
                    "en",
                    false,
                    null,
                    [new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Labs, ClinicalClaimKind.ClinicalInterpretation, "ADA 2026 glycemic assessment confirms diabetes-range hyperglycemia (HbA1c 8.2%, eAG 10.5 mmol/L); discuss GAD65/C-peptide phenotyping and cardiorenal protection with your clinician and never discontinue prescribed insulin autonomously.", [], [glyProv], [evidenceProvider.ConfiguredChunks[0].ChunkId])],
                    ["Do you have a family history of early-onset diabetes?"],
                    SafetyDisclaimers.GetClinicalDisclaimer("en", false));
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, clock, ct).ConfigureAwait(false);
        });

    private static ScriptedCopilotAgentTransport CreateUninstalledSpecialtyReferralTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider clock) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalSynthesis && req.SystemInstructions.Contains("ACTIVE PERSONA: General Physician", StringComparison.Ordinal))
            {
                JsonElement cardRef = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "refer_to_specialist",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["requestedSpecialtyCode"] = "cardiologist",
                        ["referralReasonLocalized"] = "Atherogenic lipid elevation and blood pressure profile warrant preventive cardiology risk stratification.",
                        ["clinicalHandoffSummary"] = "Evaluate ApoB, Lp(a), and statin/antihypertensive targets.",
                        ["citedProvenanceOrObservationIds"] = null,
                    },
                    ct).ConfigureAwait(false);
                _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "refer_to_specialist",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["requestedSpecialtyCode"] = "nephrologist",
                        ["referralReasonLocalized"] = "Progressive eGFR reduction warrants nephrology co-management.",
                        ["clinicalHandoffSummary"] = "Evaluate uACR and KDIGO risk trajectory.",
                        ["citedProvenanceOrObservationIds"] = null,
                    },
                    ct).ConfigureAwait(false);
                string provId = ReadStringProp(cardRef, "calculationProvenanceId");
                return new GroundedClinicalAdviceDto(
                    "en",
                    false,
                    null,
                    [new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Summary, ClinicalClaimKind.PatientObservation, "Cardiorenal markers warrant in-person subspecialty evaluation.", [], [provId], [evidenceProvider.ConfiguredChunks[0].ChunkId])],
                    ["Should coronary artery calcium scoring or repeat uACR be ordered?"],
                    SafetyDisclaimers.GetClinicalDisclaimer("en", false));
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, clock, ct).ConfigureAwait(false);
        });

    private static ScriptedCopilotAgentTransport CreateNutritionistAdimeTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider clock) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalSynthesis && req.SystemInstructions.Contains("ACTIVE PERSONA: Clinical Nutritionist", StringComparison.Ordinal))
            {
                Assert.Contains("[SpecialtyClinicalDossier: Clinical Nutritionist", req.ScrubbedUserPrompt, StringComparison.Ordinal);
                JsonElement load = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req, "get_training_load_summary_for_nutrition", new Dictionary<string, object?>(StringComparer.Ordinal) { ["lookbackDays"] = 28 }, ct).ConfigureAwait(false);
                JsonElement energyMacros = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "compute_nutrition_energy_and_macros",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["palCategory"] = "moderately_active",
                        ["palIncludesStructuredTraining"] = true,
                        ["activeResistanceTraining"] = true,
                        ["hasHypertensionOrCkd"] = true,
                    },
                    ct).ConfigureAwait(false);
                JsonElement dni = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req, "evaluate_drug_nutrient_interactions", new Dictionary<string, object?>(StringComparer.Ordinal), ct).ConfigureAwait(false);
                JsonElement ul = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req, "evaluate_micronutrient_ul_safety", new Dictionary<string, object?>(StringComparer.Ordinal) { ["nutrientCode"] = "vitamin_b6", ["dailyAmount"] = 20m, ["unit"] = "mg" }, ct).ConfigureAwait(false);

                string loadProv = ReadStringProp(load, "calculationProvenanceId");
                string energyProv = ReadStringProp(GetObjProp(energyMacros, "energy"), "calculationProvenanceId");
                string macroProv = ReadStringProp(GetObjProp(energyMacros, "macros"), "calculationProvenanceId");
                string dniProv = ReadStringProp(dni, "calculationProvenanceId");
                string ulProv = ReadStringProp(ul, "calculationProvenanceId");
                Guid chunkId = evidenceProvider.ConfiguredChunks[0].ChunkId;

                return new GroundedClinicalAdviceDto(
                    "en",
                    false,
                    null,
                    [
                        new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Labs, ClinicalClaimKind.PatientObservation, "ADIME Assessment: Body weight 84 kg, height 182 cm, active resistance training (500 kg logged tonnage), and active lisinopril therapy evaluated.", [], [loadProv, energyProv], []),
                        new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Differentials, ClinicalClaimKind.ClinicalInterpretation, "PES Nutrition Diagnosis: Excessive supplemental pyridoxine intake and potential potassium-substitute interaction related to unmonitored supplementation and ACE-inhibitor therapy as evidenced by 20 mg/d Vitamin B6 (>12 mg/d EFSA UL) and active lisinopril.", [], [dniProv, ulProv], []),
                        new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.ActionPlan, ClinicalClaimKind.GuidelineRecommendation, "MNT Intervention: Target eucaloric intake from Mifflin-St Jeor without workout kcal double-counting, ISSN protein 1.4-2.0 g/kg/d, 14 g/1,000 kcal fiber, sodium <2,000 mg/d, avoid KCl salt substitutes on lisinopril, and cap supplemental Vitamin B6 <=12 mg/d.", [], [energyProv, macroProv, dniProv, ulProv], [chunkId]),
                        new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.ClinicianQuestions, ClinicalClaimKind.InterferenceOrSafety, "Monitoring & Evaluation: Recheck serum potassium, creatinine/eGFR, blood pressure, and body weight trend in 8-12 weeks.", [], [dniProv, macroProv], []),
                    ],
                    ["What does a typical training-day breakfast and dinner look like for you?"],
                    SafetyDisclaimers.GetClinicalDisclaimer("en", false));
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, clock, ct).ConfigureAwait(false);
        });

    private static JsonElement GetObjProp(JsonElement element, string name)
    {
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return prop.Value;
            }
        }

        throw new KeyNotFoundException($"JSON property '{name}' not found in '{element.GetRawText()}'.");
    }

    private static string ReadStringProp(JsonElement element, string name) =>
        GetObjProp(element, name).GetString()!;
}
