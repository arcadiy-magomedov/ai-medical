using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Steward;
using AiMedical.Domain.Training;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Ingestion;
using AiMedical.Harness.Sandbox;
using AiMedical.Harness.Security;
using AiMedical.Harness.Steward;
using AiMedical.Harness.Training;
using AiMedical.Storage.Charts;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.AI;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed partial class SotaV2EndToEndAndCalibrationTests
{
    [Fact]
    [Trait("Tier", "Unit")]
    public void PageScanClassifier_ClassifiesBornDigitalPdfOnLinuxPdfPig()
    {
        SyntheticClinicalPdfSpec spec = new(
            LocaleTag: "en-US",
            PatientFullName: "Alex Rivera",
            PatientDateOfBirth: new DateOnly(1988, 4, 12),
            SyntheticBirthNumber: null,
            FacilityName: "City Lab",
            SpecimenCollectedAtUtc: new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero),
            LabRows:
            [
                new SyntheticLabPdfRowSpec("Hemoglobin", "148", "g/L", "130 - 175", "N"),
                new SyntheticLabPdfRowSpec("Glucose", "5.1", "mmol/L", "3.9 - 5.6", "N"),
            ],
            UseFlateCompression: false,
            EncodeStringsAsUtf16Hex: false);
        ReadOnlyMemory<byte> pdfBytes = SyntheticClinicalPdfGenerator.GeneratePdfBytes(spec);

        IReadOnlyList<PdfPageScanClassification> pages = PageScanClassifier.ClassifyPdfPages(pdfBytes);
        Assert.Single(pages);
        Assert.Equal(PageExtractionRoute.BornDigitalLayer, pages[0].Route);
        Assert.True(pages[0].TextLayerCharCount >= PageScanClassifier.MinPageTextChars);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task PreEgressVisionPrivacyGate_FailsClosedByDefault_BlocksDobConflict_AndStripsPngTextChunks_Async()
    {
        PatientProfile active = new(
            UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow()), PatientRelationship.Self, "Alex Rivera", "Alex Rivera",
            [], SexAtBirth.Male, new DateOnly(1988, 4, 12), null, [], [], false,
            _workspace.Clock.GetUtcNow(), _workspace.Clock.GetUtcNow(), IsDemographicsConfirmed: true);

        byte[] cleanPng = await CreateSamplePngWithInjectedMetadataChunkAsync().ConfigureAwait(true);
        Assert.Contains("SecretAuthorGPS", Encoding.ASCII.GetString(cleanPng), StringComparison.Ordinal);

        VisionPrivacyGateDecision disabledByDefault = PreEgressVisionPrivacyGate.EvaluateAndSanitize(
            cleanPng, active, [active], localHeaderName: null, localHeaderDob: null);
        Assert.False(disabledByDefault.IsEgressPermitted);
        Assert.Equal("vision_disabled_default", disabledByDefault.DenialReasonCode);

        VisionPrivacyGateDecision dobConflictBlocked = PreEgressVisionPrivacyGate.EvaluateAndSanitize(
            cleanPng, active, [active], "Other Person", new DateOnly(1992, 1, 1),
            VisionEgressMode.LoopbackOnly, new Uri("http://127.0.0.1:11434/v1"));
        Assert.False(dobConflictBlocked.IsEgressPermitted);
        Assert.Equal("identity_quarantine_pre_egress", dobConflictBlocked.DenialReasonCode);

        VisionPrivacyGateDecision loopbackClean = PreEgressVisionPrivacyGate.EvaluateAndSanitize(
            cleanPng, active, [active], null, null,
            VisionEgressMode.LoopbackOnly, new Uri("http://127.0.0.1:11434/v1"));
        Assert.True(loopbackClean.IsEgressPermitted);
        Assert.DoesNotContain("SecretAuthorGPS", Encoding.ASCII.GetString(loopbackClean.SanitizedPixelOnlyBytes.Span), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void TableRuleExtractor_MapsMultilingualHeaders_SplitsDualPanelsAndBp_SkipsFooters_AndFramesRemainder()
    {
        const string reportPage = """
            Collection Date: 2026-11-20
            Date of Birth: 1988-04-12
            | Показатель | Результат | Ед. изм. | Референс | Test | Result | Unit | Reference |
            | --- | --- | --- | --- | --- | --- | --- | --- |
            | Гемоглобин | 151 | г/л | 130-175 | Ferritin | 84↑ | ng/mL | 30-400 |
            | Артериальное давление | 128/82 | мм рт. ст. | | Reviewed by | Dr. Novak | | |
            Page 1 of 2
            Ultrasound liver parenchyma homogeneous without focal lesions.
            """;

        TableRuleExtractionResult res = TableRuleExtractor.ExtractPage(reportPage, pageNumber: 1);
        Assert.Equal(new DateOnly(2026, 11, 20), res.DetectedSpecimenDate);
        Assert.Equal(4, res.Readings.Count);
        Assert.Contains(res.Readings, static r => string.Equals(r.NameText, "Гемоглобин", StringComparison.Ordinal) && string.Equals(r.ValueText, "151", StringComparison.Ordinal));
        Assert.Contains(res.Readings, static r => string.Equals(r.NameText, "Ferritin", StringComparison.Ordinal) && string.Equals(r.ValueText, "84", StringComparison.Ordinal) && string.Equals(r.PrintedFlagText, "H", StringComparison.Ordinal));
        Assert.Contains(res.Readings, static r => string.Equals(r.NameText, "Systolic blood pressure", StringComparison.Ordinal) && string.Equals(r.ValueText, "128", StringComparison.Ordinal) && r.SplitFromBloodPressurePair);
        Assert.Contains(res.Readings, static r => string.Equals(r.NameText, "Diastolic blood pressure", StringComparison.Ordinal) && string.Equals(r.ValueText, "82", StringComparison.Ordinal) && r.SplitFromBloodPressurePair);
        Assert.DoesNotContain(res.Readings, static r => r.NameText.Contains("Reviewed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(TableRuleExtractor.RemainderProseHeader, res.RemainderProseText, StringComparison.Ordinal);
        Assert.Contains("Ultrasound liver parenchyma", res.RemainderProseText, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void ProseGate_AndJournalSentenceValidator_EnforceExactQuote_NegationLock_SubjectFilter_AndBpSplit()
    {
        PatientProfile patient = new(
            UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow()), PatientRelationship.Self, "Alex Rivera", "Alex Rivera",
            [], SexAtBirth.Male, new DateOnly(1988, 4, 12), null, [], [], false,
            _workspace.Clock.GetUtcNow(), _workspace.Clock.GetUtcNow(), IsDemographicsConfirmed: true);

        const string note = "Patient Alex Rivera assessed: mild fatty liver noted; no portal hypertension.";
        IReadOnlyList<ProseExtractedFactDraft> verifiedProse = ClinicalProseFactGate.VerifyAndScrubProseFacts(
            note,
            [
                new ProseExtractedFactDraft(ProseExtractedFactKind.ImagingOrProcedureFinding, "mild fatty liver noted", "fatty liver", "", "", "present"),
                new ProseExtractedFactDraft(ProseExtractedFactKind.DiagnosisOrCondition, "invented cirrhosis quote", "cirrhosis", "", "", "present"),
            ],
            patient);
        Assert.Single(verifiedProse);
        Assert.Equal("fatty liver", verifiedProse[0].NameText);

        const string msg = "headache since last night, BP 148/94, no fever, my mom has diabetes, worried it might be stroke, stopped ibuprofen";
        IReadOnlyList<ValidatedJournalEntry> journal = JournalSentenceValidator.ValidateEntries(
            msg,
            [
                new JournalRawEntryCandidate("headache since last night", "symptom", "headache"),
                new JournalRawEntryCandidate("BP 148/94", "measurement", "BP", "148/94", "mmHg"),
                new JournalRawEntryCandidate("no fever", "symptom", "fever", Assertion: "present"),
                new JournalRawEntryCandidate("my mom has diabetes", "condition", "diabetes", Subject: "other"),
                new JournalRawEntryCandidate("worried it might be stroke", "condition", "stroke", Assertion: "hypothetical"),
                new JournalRawEntryCandidate("stopped ibuprofen", "medication", "ibuprofen", Assertion: "stopped"),
                new JournalRawEntryCandidate("hallucinated cough", "symptom", "cough"),
            ]);

        Assert.Contains(journal, static e => e.IsAccepted && string.Equals(e.NameText, "headache", StringComparison.Ordinal) && string.Equals(e.AssertionPolarity, "present", StringComparison.Ordinal));
        Assert.Contains(journal, static e => e.IsAccepted && string.Equals(e.NameText, "Systolic blood pressure", StringComparison.Ordinal) && string.Equals(e.ValueText, "148", StringComparison.Ordinal));
        Assert.Contains(journal, static e => e.IsAccepted && string.Equals(e.NameText, "Diastolic blood pressure", StringComparison.Ordinal) && string.Equals(e.ValueText, "94", StringComparison.Ordinal));
        Assert.Contains(journal, static e => e.IsAccepted && string.Equals(e.NameText, "fever", StringComparison.Ordinal) && string.Equals(e.AssertionPolarity, "absent_negated", StringComparison.Ordinal));
        Assert.Contains(journal, static e => !e.IsAccepted && string.Equals(e.SkipReasonCode, "someone_else", StringComparison.Ordinal));
        Assert.Contains(journal, static e => !e.IsAccepted && string.Equals(e.SkipReasonCode, "hypothetical", StringComparison.Ordinal));
        Assert.Contains(journal, static e => e.IsAccepted && string.Equals(e.NameText, "ibuprofen", StringComparison.Ordinal) && e.ClosesActiveMedication);
        Assert.Contains(journal, static e => !e.IsAccepted && string.Equals(e.SkipReasonCode, "not_in_sentence", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StewardIntegrityGate_Compiler_FlatTools_AndJsSandbox_EnforceAllSotaV2SecurityInvariants_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, _) = await ProvisionSinglePatientVaultAsync(ct).ConfigureAwait(true);
        PatientExecutionScope exec = new(userId, patient.PatientId, PatientRelationship.Self, 100L, 0, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        SqlitePatientClinicalScope scope = new(exec, factory, _workspace.Clock);
        StandardizationEngine engine = new(TerminologyBundle.Default);

        (ActiveSeriesObservationRecord altRow, string altSeries) = await SeedTwoAltObservationsAsync(scope, engine, ct).ConfigureAwait(true);

        StewardIntegrityCheckResult badCheck = StewardIntegrityGate.VerifyTuples(
        [
            new StewardFactTupleDto($"obs:{altRow.ObservationId:D}", altSeries, "biomarkers", "999", "U/L", "", altRow.LocalDate, "final", "present", "Wrong value"),
            new StewardFactTupleDto($"obs:{altRow.ObservationId:D}", altSeries, "biomarkers", "68", "U/L", "", altRow.LocalDate, "final", "present", "Drug-induced liver injury"),
        ], [altRow], [], []);
        Assert.False(badCheck.IsFullyVerified);
        Assert.Empty(badCheck.AcceptedFacts);

        LlmPromptPiiScrubber scrubber = new(LlmPromptPiiScrubber.ExtractKnownPatientNames(patient));
        StewardClinicalPassportDto passport = await StewardPassportCompiler
            .GetOrCompileCurrentPassportAsync(scope, patient, scrubber, _workspace.Clock.GetUtcNow(), ct).ConfigureAwait(true);
        Assert.Single(passport.VerifiedFacts);

        await VerifyFlatToolsAndSandboxOnScopeAsync(scope, patient, scrubber, altSeries, ct).ConfigureAwait(true);
    }

    private async Task<(ActiveSeriesObservationRecord Latest, string SeriesId)> SeedTwoAltObservationsAsync(
        SqlitePatientClinicalScope scope,
        StandardizationEngine engine,
        CancellationToken ct)
    {
        DateOnly d1 = new(2026, 5, 1);
        DateOnly d2 = new(2026, 11, 1);
        Guid obs1 = UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow());
        Guid obs2 = UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow().AddSeconds(1));
        StandardizedReadingResult alt1 = engine.Standardize(new StandardizationDraftInput("ALT", "24", "U/L", "<41", LocalDate: d1));
        StandardizedReadingResult alt2 = engine.Standardize(new StandardizationDraftInput("ALT", "68", "U/L", "<41", LocalDate: d2));
        IReadOnlyList<ActiveSeriesObservationRecord> saved = await scope.AppendSeriesObservationsAsync(
        [
            new WriteSeriesObservationRequest(obs1, alt1, ObservationKind.Measurement, "lab_report", new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero), d1),
            new WriteSeriesObservationRequest(obs2, alt2, ObservationKind.Measurement, "lab_report", new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero), d2),
        ], ct).ConfigureAwait(false);
        return (saved[^1], alt2.SeriesId);
    }

    private async Task VerifyFlatToolsAndSandboxOnScopeAsync(
        SqlitePatientClinicalScope scope,
        PatientProfile patient,
        LlmPromptPiiScrubber scrubber,
        string altSeries,
        CancellationToken ct)
    {
        ClinicalTurnLedger ledger = new();
        ledger.RecordPatientProfile(patient);
        ClinicalScopedToolContext ctx = new(scope, ledger, new StaticBiomedicalEvidenceProvider(_workspace.Clock), new OutboundPhiQueryFirewall(), scrubber, LlmPromptPiiScrubber.ExtractKnownPatientNames(patient), _workspace.Clock);
        IReadOnlyList<AIFunction> tools = ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalLabAnalyst, ctx);

        AIFunction queryInd = tools.Single(static t => string.Equals(t.Name, "query_health_indicators", StringComparison.Ordinal));
        object? catObj = await queryInd.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?>(StringComparer.Ordinal), StringComparer.Ordinal), ct).ConfigureAwait(false);
        Assert.Contains("use_indicators", JsonSerializer.Serialize(catObj), StringComparison.Ordinal);

        AIFunction cmpTool = tools.Single(static t => string.Equals(t.Name, "compute_series_comparison", StringComparison.Ordinal));
        int calcCountBefore = ledger.CalculationsByProvenanceId.Count;
        _ = await cmpTool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["seriesId"] = altSeries,
            ["windowAStart"] = "2026-04-01",
            ["windowAEnd"] = "2026-06-01",
            ["windowBStart"] = "2026-10-01",
            ["windowBEnd"] = "2026-11-15",
        }, StringComparer.Ordinal), ct).ConfigureAwait(false);
        Assert.Equal(calcCountBefore + 1, ledger.CalculationsByProvenanceId.Count);

        AIFunction jsTool = tools.Single(static t => string.Equals(t.Name, "code_exec", StringComparison.Ordinal));
        object? jsRes = await jsTool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = "return data.map(r => r.value).reduce((a, b) => a + b, 0);",
        }, StringComparer.Ordinal), ct).ConfigureAwait(false);
        string jsJson = JsonSerializer.Serialize(jsRes);
        Assert.Contains("92", jsJson, StringComparison.Ordinal);
        Assert.Contains("exploratory_untrusted", jsJson, StringComparison.Ordinal);
        Assert.Equal(calcCountBefore + 1, ledger.CalculationsByProvenanceId.Count);

        SandboxExecutionResult dateBlocked = await DeterministicJsSandbox.ExecuteAsync("new Date()", ct: ct).ConfigureAwait(false);
        Assert.Equal(1, dateBlocked.ExitCode);
        SandboxExecutionResult infLoop = await DeterministicJsSandbox.ExecuteAsync("while(true) {}", ct: ct).ConfigureAwait(false);
        Assert.Equal(124, infLoop.ExitCode);
    }

    [Fact]
    public async Task PersonalTrainerHarnessOrchestrator_PrehydratePrerequisites_PopulatesLedgerBeforeCoachTurn_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, _) = await ProvisionSinglePatientVaultAsync(ct).ConfigureAwait(true);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        TrainerExecutionScope exec = new(userId, patient.PatientId, PatientRelationship.Self, 100L, 5, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        SqliteTrainerPatientScope trainerScope = new(exec, factory, _workspace.Clock);

        TrainingGoalDto goal = await trainerScope.SetTrainingGoalAsync(
            new SetTrainingGoalRequestDto(TrainingGoalType.Hypertrophy, "Strength progression", null, 3, 60, ["barbell_rack"], now), ct).ConfigureAwait(true);
        _ = await trainerScope.LogWorkoutSessionAsync(
            new LogWorkoutSessionRequestDto(now.AddDays(-2), "RDL 3x8 @ 70kg",
                [new LoggedWorkoutSetInputDto(1, "romanian_deadlift", "Romanian Deadlift", MovementPattern.Hinge, false, 8, 70m, null, null, 2, 7.5m, false, null, null, null)]), ct).ConfigureAwait(true);

        StaticBiomedicalEvidenceProvider evidence = new(_workspace.Clock);
        using ScriptedCopilotAgentTransport zeroToolCoachTransport = BuildZeroToolRoutineTransport(goal.GoalId, now);

        PersonalTrainerTurnResultDto blocked = await new PersonalTrainerHarnessOrchestrator(zeroToolCoachTransport, evidence, _workspace.Clock)
            .ExecuteTurnAsync(trainerScope, "Write my next routine", ct: ct).ConfigureAwait(true);
        Assert.True(blocked.UsedDeterministicSafeFallback);
        Assert.False(blocked.SafetyVerdict.PrerequisiteToolsVerified);

        PersonalTrainerTurnResultDto result = await new PersonalTrainerHarnessOrchestrator(zeroToolCoachTransport, evidence, _workspace.Clock) { PrehydratePrerequisites = true }
            .ExecuteTurnAsync(trainerScope, "Write my next routine", ct: ct).ConfigureAwait(true);
        Assert.False(result.UsedDeterministicSafeFallback);
        Assert.True(result.SafetyVerdict.PrerequisiteToolsVerified);
        Assert.NotNull(result.SavedRoutine);
    }

    private static ScriptedCopilotAgentTransport BuildZeroToolRoutineTransport(Guid goalId, DateTimeOffset fallbackNow) =>
        new((req, _) =>
        {
            if (req.Role == AgentRoleKind.PersonalTrainerSafetyVerifier)
            {
                return Task.FromResult<object>(new TrainerSafetyVerdictDto(VerdictDecision.Allow, true, true, true, true, true, true, true, [], []));
            }

            const string prefix = "VerifiedInTurnTrainingDiaryAnalysis: ";
            DateTimeOffset watermark = fallbackNow;
            int sessions = 1;
            string provId = "missing-prov";
            foreach (string line in req.ScrubbedUserPrompt.Split('\n'))
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    TrainingDiaryAnalysisDto? parsed = JsonSerializer.Deserialize<TrainingDiaryAnalysisDto>(line[prefix.Length..].Trim());
                    if (parsed is not null)
                    {
                        watermark = parsed.BasedOnDiaryThroughUtc;
                        sessions = parsed.AnalyzedSessionCount;
                        provId = parsed.CalculationProvenanceIds[0];
                    }
                }
            }

            TrainingRoutineProposalDto proposal = new(
                RoutineId: UuidV7.NewUuidV7(watermark),
                GoalId: goalId,
                Title: "Posterior Chain Routine",
                BasedOnDiaryThroughUtc: watermark,
                AnalyzedSessionCount: sessions,
                ExertionalRedFlagStopTriggered: false,
                ExertionalRedFlagEscalationMessage: null,
                AppliedMedicalConstraintNotes: ["Standard adult progression."],
                WorkoutDays:
                [
                    new PrescribedWorkoutDayDto(1, "Day 1",
                        [new PrescribedExerciseDto("romanian_deadlift", "Romanian Deadlift", "hinge", 3, 8, 10, 72.5m, 7.5m, 2, 120, "Neutral spine.")]),
                ],
                CalculationProvenanceIds: [provId],
                EvidenceCitations: [],
                UserLanguageTag: "en");

            return Task.FromResult<object>(new PersonalTrainerAgentDraftDto(
                "en", "Structured routine ready.", proposal, AiMedical.Harness.Localization.SafetyDisclaimers.GetPersonalTrainerDisclaimer("en", isPediatric: false)));
        });

    [Fact]
    public async Task HitlStagingRepository_ConfirmAllCommitsStandardizedRows_AndDiscardWritesZeroRows_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, ReadOnlyMemory<byte> salt, PatientProfile patient, SqlCipherConnectionFactory factory, _) =
            await ProvisionSinglePatientVaultAsync(ct).ConfigureAwait(true);
        PatientExecutionScope exec = new(userId, patient.PatientId, PatientRelationship.Self, 100L, 0, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        SqlitePatientClinicalScope scope = new(exec, factory, _workspace.Clock);
        SqliteExtractionStagingRepository repo = new(factory, _workspace.Clock);
        StandardizationEngine engine = new(TerminologyBundle.Default);

        Guid discardId = UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow());
        StagedExtractionDraftRecord dropDraft = new(
            discardId, patient.PatientId, null, "vlm:page@v2", "awaiting_user_confirmation", true,
            [new TableExtractedReadingDraft(1, 0, "Chemistry", "Glucose", "5.2", "mmol/L", "3.9-5.6", "")], [], _workspace.Clock.GetUtcNow());
        await repo.StageDraftAsync(userId, salt, dropDraft, ct).ConfigureAwait(true);
        await repo.DiscardDraftAsync(userId, salt, patient.PatientId, discardId, ct).ConfigureAwait(true);
        Assert.Equal(0, await repo.ConfirmAndCommitDraftAsync(userId, salt, scope, patient.PatientId, discardId, engine, new DateOnly(2026, 11, 20), ct).ConfigureAwait(true));

        Guid confirmId = UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow().AddSeconds(1));
        StagedExtractionDraftRecord okDraft = new(
            confirmId, patient.PatientId, null, "vlm:page@v2", "awaiting_user_confirmation", true,
            [new TableExtractedReadingDraft(1, 0, "Lipids", "LDL Cholesterol", "96", "mg/dL", "<130", "")], [], _workspace.Clock.GetUtcNow());
        await repo.StageDraftAsync(userId, salt, okDraft, ct).ConfigureAwait(true);
        int written = await repo.ConfirmAndCommitDraftAsync(userId, salt, scope, patient.PatientId, confirmId, engine, new DateOnly(2026, 11, 20), ct).ConfigureAwait(true);
        Assert.Equal(1, written);

        IReadOnlyList<ActiveSeriesObservationRecord> active = await scope.QueryActiveSeriesObservationsAsync(null, null, null, 10, ct).ConfigureAwait(true);
        Assert.Single(active);
        Assert.Equal("mmol/L", active[0].CanonicalUnitUcum);
    }

    private static async Task<byte[]> CreateSamplePngWithInjectedMetadataChunkAsync()
    {
        InMemoryClinicalChartRenderer renderer = new();
        DateTimeOffset t0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ClinicalBiomarkerChartSpecDto spec = new(
            LoincCode.Parse("718-7"), UcumUnit.Parse("g/L"), "Hgb", "Sub", "Date", "g/L", "en-US",
            [new ClinicalBiomarkerChartPointDto(t0, 145m, LabAbnormalityClassification.Normal)], []);
        byte[] rawPng = (await renderer.RenderBiomarkerChartPngAsync(spec, CancellationToken.None).ConfigureAwait(false)).ToArray();

        byte[] payload = Encoding.ASCII.GetBytes("Author\0SecretAuthorGPS");
        byte[] textChunk = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(textChunk.AsSpan(0, 4), (uint)payload.Length);
        Encoding.ASCII.GetBytes("tEXt").CopyTo(textChunk.AsSpan(4, 4));
        payload.CopyTo(textChunk.AsSpan(8));

        int iendOffset = rawPng.Length - 12;
        byte[] combined = new byte[rawPng.Length + textChunk.Length];
        rawPng.AsSpan(0, iendOffset).CopyTo(combined);
        textChunk.CopyTo(combined.AsSpan(iendOffset));
        rawPng.AsSpan(iendOffset).CopyTo(combined.AsSpan(iendOffset + textChunk.Length));
        return combined;
    }
}
