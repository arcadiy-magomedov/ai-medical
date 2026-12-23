using System.Security.Cryptography;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Transport;
using AiMedical.Cli;
using AiMedical.ClinicalEngine.Longitudinal;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Longitudinal;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Storage.Charts;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

[Trait("Tier", "Integration")]
public sealed partial class SotaV2EndToEndAndCalibrationTests : IDisposable
{
    private readonly TempVaultWorkspace _workspace = new();
    private readonly VaultKeyManager _keyManager;

    public SotaV2EndToEndAndCalibrationTests()
    {
        _keyManager = new VaultKeyManager(_workspace.DataRoot);
    }

    public void Dispose()
    {
        _keyManager.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    public async Task DurableJobEngine_LeaseFencing_EffectReceipts_AndOutbox_EnforceSingleOwnerDelivery_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, SqliteControlPlaneRepository controlRepo) =
            await ProvisionSinglePatientVaultAsync(ct).ConfigureAwait(true);
        SqliteBackgroundJobRepository repo = new(factory, controlRepo, _workspace.Clock);
        DateTimeOffset t0 = _workspace.Clock.GetUtcNow();

        Guid jobId = UuidV7.NewUuidV7(t0);
        BackgroundJobRecord queued = await repo.EnqueueOrGetJobAsync(
            userId,
            new EnqueueBackgroundJobRequest(
                jobId, patient.PatientId, 9001L, 42L, 42L, 0, null, TopicPurpose.Clinical, null, 1L,
                BackgroundJobKind.ClinicalConsultation, "{\"text\":\"check labs\"}", t0),
            ct).ConfigureAwait(true);
        Assert.Equal(BackgroundJobStatus.Queued, queued.JobStatus);

        BackgroundJobRecord? worker1 = await repo.TryClaimJobAsync(userId, jobId, "worker-a", TimeSpan.FromSeconds(30), t0, ct).ConfigureAwait(true);
        Assert.NotNull(worker1);
        Assert.Equal(1L, worker1.LeaseGeneration);

        JobEffectReceiptRecord receiptIn = new(jobId, "stage:triage", "ent-1", "{\"ok\":true}", t0.AddSeconds(5));
        bool checkpointSaved = await repo.TryAdvanceCheckpointAsync(
            userId, jobId, worker1.LeaseGeneration, "synthesis", "{\"step\":1}", receiptIn, t0.AddSeconds(5), ct).ConfigureAwait(true);
        Assert.True(checkpointSaved);

        JobEffectReceiptRecord? receipt = await repo.GetEffectReceiptAsync(userId, jobId, "stage:triage", ct).ConfigureAwait(true);
        Assert.NotNull(receipt);
        Assert.Equal("{\"ok\":true}", receipt.ReceiptJson);

        DateTimeOffset tExpired = t0.AddMinutes(2);
        BackgroundJobRecord? worker2 = await repo.TryClaimJobAsync(userId, jobId, "worker-b", TimeSpan.FromSeconds(30), tExpired, ct).ConfigureAwait(true);
        Assert.NotNull(worker2);
        Assert.Equal(2L, worker2.LeaseGeneration);

        bool staleWorker1Outbox = await repo.TryStageReadyToDeliverAsync(
            userId, jobId, worker1.LeaseGeneration, "{\"text\":\"stale\"}", tExpired, ct).ConfigureAwait(true);
        Assert.False(staleWorker1Outbox);

        bool freshWorker2Outbox = await repo.TryStageReadyToDeliverAsync(
            userId, jobId, worker2.LeaseGeneration, "{\"text\":\"verified\"}", tExpired, ct).ConfigureAwait(true);
        Assert.True(freshWorker2Outbox);

        Assert.Empty(await repo.ListClaimableJobsAsync(userId, tExpired.AddSeconds(1), 10, ct).ConfigureAwait(true));
        Assert.Null(await repo.TryClaimJobAsync(userId, jobId, "recovery", TimeSpan.FromSeconds(30), tExpired.AddSeconds(1), ct).ConfigureAwait(true));
        Assert.Equal(jobId, Assert.Single(await repo.ListClaimableJobsAsync(userId, tExpired.AddSeconds(30), 10, ct).ConfigureAwait(true)).JobId);
        Assert.True(await repo.TryMarkCompletedAsync(userId, jobId, worker2.LeaseGeneration, 777, tExpired.AddSeconds(1), ct).ConfigureAwait(true));
    }

    [Fact]
    public async Task ClinicalHistory_UsesOnlyPreviousDeliveredOutboxesInTheSameChatCompartment_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, SqliteControlPlaneRepository controlRepo) =
            await ProvisionSinglePatientVaultAsync(ct).ConfigureAwait(true);
        var repo = new SqliteBackgroundJobRepository(factory, controlRepo, _workspace.Clock);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();

        async Task<Guid> StageAsync(long updateId, int threadId, bool delivered)
        {
            Guid id = UuidV7.NewUuidV7(now);
            _ = await repo.EnqueueOrGetJobAsync(userId,
                new EnqueueBackgroundJobRequest(id, patient.PatientId, updateId, 42L, 42L, threadId, null, TopicPurpose.Clinical,
                    null, 1L, BackgroundJobKind.ClinicalConsultation, "{}", now), ct).ConfigureAwait(false);
            BackgroundJobRecord? job = await repo.TryClaimJobAsync(userId, id, "test", TimeSpan.FromMinutes(1), now, ct).ConfigureAwait(false);
            Assert.NotNull(job);
            Assert.True(await repo.TryStageReadyToDeliverAsync(userId, id, job.LeaseGeneration,
                $"{{\"turn\":{updateId}}}", now, ct).ConfigureAwait(false));
            if (delivered)
            {
                Assert.True(await repo.TryMarkCompletedAsync(userId, id, job.LeaseGeneration, 123, now, ct).ConfigureAwait(false));
            }

            return id;
        }

        Guid first = await StageAsync(1, 0, true).ConfigureAwait(true);
        _ = await StageAsync(2, 0, false).ConfigureAwait(true);
        _ = await StageAsync(3, 101, true).ConfigureAwait(true);
        Guid replay = await StageAsync(4, 0, false).ConfigureAwait(true);
        _ = await StageAsync(5, 0, true).ConfigureAwait(true);
        Assert.Null(await repo.GetPrecedingClinicalOutboxAsync(userId, first, ct).ConfigureAwait(true));
        Assert.Equal("{\"turn\":1}", await repo.GetPrecedingClinicalOutboxAsync(userId, replay, ct).ConfigureAwait(true));
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task TerminologyBundle_AndCliVocabularyVerify_ValidateAllOfflineAssetsAndSeriesUnification_Async()
    {
        TerminologyBundle bundle = TerminologyBundle.Default;
        Assert.True(bundle.LoincCodeCount >= 8000);
        Assert.True(bundle.AliasKeyCount >= 100_000);
        Assert.Equal(1218, bundle.Icpc3CodeCount);
        Assert.True(bundle.MolarAnalyteCount >= 160);
        Assert.True(bundle.BiologicalVariationCount >= 25);

        using StringWriter stdout = new();
        using StringWriter stderr = new();
        int exitCode = await CliApplication.RunAsync(
            ["vocabulary", "verify", "--json"],
            stdout,
            stderr,
            _workspace.CreateCliEnvironment(),
            _workspace.Clock,
            cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(0, exitCode);
        Assert.Contains("\"ok\":true", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"icpc3Count\":1218", stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void StandardizationEngine_UnifiesCrossUnitMolarAndMassSeries_AcrossEnRuCs_AndEnforcesRefusalGuards()
    {
        StandardizationEngine engine = new(TerminologyBundle.Default);
        DateOnly d = new(2026, 11, 15);

        StandardizedReadingResult enMmol = engine.Standardize(new StandardizationDraftInput("LDL-C", "2.48", "mmol/L", "<3.4", LocalDate: d));
        StandardizedReadingResult usMgDl = engine.Standardize(new StandardizationDraftInput("LDL Cholesterol", "96", "mg/dL", "<130", LocalDate: d));
        StandardizedReadingResult ruMmol = engine.Standardize(new StandardizationDraftInput("Холестерин ЛПНП", "2,48", "ммоль/л", LocalDate: d));
        StandardizedReadingResult csMmol = engine.Standardize(new StandardizationDraftInput("LDL-cholesterol", "2,48", "mmol/l", LocalDate: d));

        Assert.Equal(CodingOutcome.Coded, enMmol.Outcome);
        Assert.Equal(enMmol.SeriesId, usMgDl.SeriesId);
        Assert.Equal(enMmol.SeriesId, ruMmol.SeriesId);
        Assert.Equal(enMmol.SeriesId, csMmol.SeriesId);
        Assert.Equal("mmol/L", usMgDl.CanonicalUnitUcum);
        Assert.InRange(usMgDl.CanonicalValue!.Value, 2.47m, 2.50m);

        StandardizedReadingResult panel = engine.Standardize(new StandardizationDraftInput("Lipid panel", "1", "", LocalDate: d));
        Assert.Equal(CodingOutcome.Refused, panel.Outcome);

        StandardizedReadingResult urineConflict = engine.Standardize(new StandardizationDraftInput("Serum Creatinine", "1200", "mg/24h", LocalDate: d));
        Assert.Equal(CodingOutcome.NeedsInput, urineConflict.Outcome);
        Assert.Equal("axis_conflict", urineConflict.ReasonKind);

        StandardizedReadingResult ruSymptom = engine.Standardize(new StandardizationDraftInput("головная боль", Kind: ObservationKind.Symptom, LocalDate: d));
        StandardizedReadingResult csSymptom = engine.Standardize(new StandardizationDraftInput("bolest hlavy", Kind: ObservationKind.Symptom, LocalDate: d));
        Assert.Equal(CodingOutcome.Coded, ruSymptom.Outcome);
        Assert.Equal(ruSymptom.SeriesId, csSymptom.SeriesId);
    }

    [Fact]
    public async Task SchemaV3_EnforcesCompositePatientForeignKeys_LinearAcyclicRevisions_AndSingleHeadProjection_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile p1, SqlCipherConnectionFactory factory, _) = await ProvisionSinglePatientVaultAsync(ct).ConfigureAwait(true);
        SqliteMedicalVaultRepository vaultRepo = new(factory);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        PatientProfile p2 = await vaultRepo.UpsertPatientProfileAsync(
            userId,
            new PatientProfile(
                UuidV7.NewUuidV7(now.AddSeconds(1)), PatientRelationship.Child, "Child Profile", "Child Profile",
                [], SexAtBirth.Male, new DateOnly(2018, 5, 10), null, [], [], false, now, now, IsDemographicsConfirmed: true),
            ct).ConfigureAwait(true);

        PatientExecutionScope exec1 = new(userId, p1.PatientId, PatientRelationship.Self, p1.DateOfBirth, p1.SexAtBirth, "en", true);
        SqlitePatientClinicalScope scope1 = new(exec1, factory, _workspace.Clock);
        StandardizationEngine engine = new(TerminologyBundle.Default);
        DateOnly d = new(2026, 11, 1);
        DateTimeOffset obsUtc = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);

        Guid rootId = UuidV7.NewUuidV7(obsUtc);
        StandardizedReadingResult hgb1 = engine.Standardize(new StandardizationDraftInput("Hemoglobin", "152", "g/L", "130-175", LocalDate: d));
        _ = await scope1.AppendSeriesObservationsAsync([new WriteSeriesObservationRequest(rootId, hgb1, ObservationKind.Measurement, "lab_report", obsUtc, d)], ct).ConfigureAwait(true);

        Guid rev2Id = UuidV7.NewUuidV7(obsUtc.AddMinutes(1));
        StandardizedReadingResult hgb2 = engine.Standardize(new StandardizationDraftInput("Hemoglobin", "154", "g/L", "130-175", LocalDate: d));
        _ = await scope1.AppendSeriesObservationsAsync(
            [new WriteSeriesObservationRequest(rev2Id, hgb2, ObservationKind.Measurement, "manual", obsUtc.AddMinutes(1), d, SupersedesObservationId: rootId)], ct).ConfigureAwait(true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope1.AppendSeriesObservationsAsync(
                [new WriteSeriesObservationRequest(UuidV7.NewUuidV7(obsUtc.AddMinutes(2)), hgb2, ObservationKind.Measurement, "manual", obsUtc.AddMinutes(2), d, SupersedesObservationId: rootId)], ct))
            .ConfigureAwait(true);

        IReadOnlyList<ActiveSeriesObservationRecord> active = await scope1.QueryActiveSeriesObservationsAsync([hgb2.SeriesId], null, null, 10, ct).ConfigureAwait(true);
        Assert.Single(active);
        Assert.Equal(rev2Id, active[0].ObservationId);
        Assert.Equal(2, active[0].RevisionSeq);

        PatientExecutionScope exec2 = new(userId, p2.PatientId, PatientRelationship.Child, p2.DateOfBirth, p2.SexAtBirth, "en", true);
        SqlitePatientClinicalScope scope2 = new(exec2, factory, _workspace.Clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope2.AppendTimelineEventsAsync(
                [new TimelineEventRecord(UuidV7.NewUuidV7(obsUtc), p2.PatientId, d, "lab_critical_flag", hgb2.SeriesId, "present", "Cross-patient spoof", "{}", $"obs:{rev2Id:D}", obsUtc)], ct))
            .ConfigureAwait(true);
    }

    [Fact]
    public async Task ActiveSeriesQuery_UnboundedModeRetainsHistoryBeyondDefaultWindow_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, _) =
            await ProvisionSinglePatientVaultAsync(ct).ConfigureAwait(true);
        PatientExecutionScope exec = new(userId, patient.PatientId, PatientRelationship.Self, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        SqlitePatientClinicalScope scope = new(exec, factory, _workspace.Clock);
        StandardizationEngine engine = new(TerminologyBundle.Default);
        StandardizedReadingResult standardized = engine.Standardize(new StandardizationDraftInput(
            "ALT", "24", "U/L", "<41", LocalDate: new DateOnly(2020, 1, 1)));

        List<WriteSeriesObservationRequest> batch = new(2_001);
        for (int i = 0; i < 2_001; i++)
        {
            DateOnly date = new DateOnly(2020, 1, 1).AddDays(i);
            DateTimeOffset observedAt = new(date.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
            batch.Add(new WriteSeriesObservationRequest(
                UuidV7.NewUuidV7(observedAt),
                standardized,
                ObservationKind.Measurement,
                "lab_report",
                observedAt,
                date));
        }

        _ = await scope.AppendSeriesObservationsAsync(batch, ct).ConfigureAwait(true);
        IReadOnlyList<ActiveSeriesObservationRecord> all = await scope
            .QueryActiveSeriesObservationsAsync(null, null, null, int.MaxValue, ct)
            .ConfigureAwait(true);

        Assert.Equal(2_001, all.Count);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void LongitudinalMath_DetectsIntraReferenceDrift_AndEnforcesPediatricHoldoutAndMultiplicityGates()
    {
        string hgbSeries = "loinc:hemoglobin|Bld|Pt|Qn|QCnc";
        List<SeriesDataPoint> steadyThenDrop =
        [
            MakePt("1", new DateOnly(2023, 1, 10), 155m, "g/L", 130m, 175m),
            MakePt("2", new DateOnly(2023, 7, 10), 154m, "g/L", 130m, 175m),
            MakePt("3", new DateOnly(2024, 1, 10), 156m, "g/L", 130m, 175m),
            MakePt("4", new DateOnly(2024, 7, 10), 155m, "g/L", 130m, 175m),
            MakePt("5", new DateOnly(2025, 1, 10), 133m, "g/L", 130m, 175m),
        ];

        SetpointEvaluationResult baselineSp = SetpointCalculator.Evaluate(hgbSeries, steadyThenDrop.GetRange(0, 4), patientAgeYears: 38);
        Assert.Equal(StationarityStatus.EligibleStationary, baselineSp.Status);
        Assert.True(133m < baselineSp.PrRiLow95!.Value);

        RcvEvaluationResult driftRcv = RcvCalculator.EvaluateLatestShift(hgbSeries, steadyThenDrop, isTargetedSingleMarker: false);
        Assert.Equal(RcvClassification.ExceedsConservativeRcv, driftRcv.Classification);
        Assert.True(driftRcv.PassesPanelMultiplicityGate);

        SetpointEvaluationResult pedBlocked = SetpointCalculator.Evaluate(hgbSeries, steadyThenDrop, patientAgeYears: 10);
        Assert.Equal(StationarityStatus.PediatricDevelopmentalExcluded, pedBlocked.Status);

        string ldlSeries = "loinc:cholesterol.in ldl|Ser/Plas|Pt|Qn|QCnc";
        List<SeriesDataPoint> ldlPts =
        [
            MakePt("a", new DateOnly(2026, 9, 1), 4.2m, "mmol/L", 0m, 3.4m),
            MakePt("b", new DateOnly(2026, 10, 1), 2.1m, "mmol/L", 0m, 3.4m),
        ];
        MedicationPlanRecord statin = new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "rxnorm:83367", "Rosuvastatin 10 mg", "rosuvastatin",
            "10", "mg", "{}", "active", new DateOnly(2026, 9, 15), null, null, 0m, [], null);
        SetpointEvaluationResult holdout = SetpointCalculator.Evaluate(ldlSeries, ldlPts, patientAgeYears: 45, [statin]);
        Assert.Equal(StationarityStatus.PostTreatmentStabilizationHoldout, holdout.Status);

        SeriesDataPoint assayA = MakePt("m1", new DateOnly(2026, 1, 1), 2.1m, "m[IU]/L", 0.4m, 4.0m, "immunoassay_a");
        SeriesDataPoint assayB = MakePt("m2", new DateOnly(2026, 6, 1), 3.4m, "m[IU]/L", 0.55m, 4.78m, "immunoassay_b");
        RcvEvaluationResult crossAssay = RcvCalculator.EvaluatePair("loinc:thyrotropin|Ser/Plas|Pt|Qn|QCnc", assayA, assayB);
        Assert.Equal(RcvClassification.UnverifiedCrossAssayShift, crossAssay.Classification);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task TheilSen_CohortComparison_AndPrRiChartRenderer_ProduceDeterministicOutputs_Async()
    {
        List<SeriesDataPoint> pts =
        [
            MakePt("1", new DateOnly(2026, 1, 1), 62m, "umol/L", 50m, 95m),
            MakePt("2", new DateOnly(2026, 3, 1), 68m, "umol/L", 50m, 95m),
            MakePt("3", new DateOnly(2026, 5, 1), 76m, "umol/L", 50m, 95m),
            MakePt("4", new DateOnly(2026, 7, 1), 85m, "umol/L", 55m, 102m),
        ];

        TheilSenTrendResult only3 = TheilSenTrendCalculator.Evaluate(pts.GetRange(0, 3));
        Assert.Null(only3.SlopePer30Days);

        TheilSenTrendResult full4 = TheilSenTrendCalculator.Evaluate(pts, positiveBaselineOrSetpoint: 65m);
        Assert.Equal(TrajectoryShapeKind.MonotonicRise, full4.Shape);
        Assert.NotNull(full4.SlopePer30Days);
        Assert.True(full4.SlopePer30Days > 0m);
        Assert.True(full4.RangesDiffer);

        SeriesComparisonResult cmp = CohortComparisonCalculator.CompareWindows(
            "loinc:creatinine|Ser/Plas|Pt|Qn|QCnc", pts,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 15),
            new DateOnly(2026, 5, 1), new DateOnly(2026, 7, 15));
        Assert.Equal(65m, cmp.BaselineWindow.Median);
        Assert.Equal(80.5m, cmp.FollowupWindow.Median);
        Assert.Equal(15.5m, cmp.MedianDelta);

        InMemoryClinicalChartRenderer renderer = new();
        DateTimeOffset t0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ClinicalBiomarkerChartSpecDto chartSpec = new(
            LoincCode.Parse("2160-0"),
            UcumUnit.Parse("umol/L"),
            "Serum Creatinine",
            "Longitudinal Trajectory",
            "Date",
            "umol/L",
            "en-US",
            [new ClinicalBiomarkerChartPointDto(t0, 62m, LabAbnormalityClassification.Normal), new ClinicalBiomarkerChartPointDto(t0.AddDays(180), 85m, LabAbnormalityClassification.Normal)],
            [new ClinicalReferenceBandSegmentDto(t0, t0.AddDays(180), 50m, 95m, "Pop RI")],
            PersonalSetpoint: 65m,
            PersonalPrRiLow: 58m,
            PersonalPrRiHigh: 72m,
            RcvExcursionTimestamps: [t0.AddDays(180)],
            MedicationMarkers: [new ClinicalChartMedicationMarkerDto(t0.AddDays(90), "+Ramipril")]);

        ReadOnlyMemory<byte> png = await renderer.RenderBiomarkerChartPngAsync(chartSpec, TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(png.Length > 1024);
        Assert.Equal(0x89, png.Span[0]);
        Assert.Equal(0x50, png.Span[1]);
    }

    private async Task<(Guid UserId, ReadOnlyMemory<byte> Salt, PatientProfile SelfPatient, SqlCipherConnectionFactory Factory, SqliteControlPlaneRepository ControlRepo)> ProvisionSinglePatientVaultAsync(CancellationToken ct)
    {
        SqlCipherConnectionFactory factory = new(_keyManager);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(false);

        SqliteControlPlaneRepository controlRepo = new(factory);
        Guid userId = UuidV7.NewUuidV7(now);
        Guid inviteId = UuidV7.NewUuidV7(now.AddMilliseconds(1));
        ReadOnlyMemory<byte> salt = VaultKeyManager.GenerateAccountSalt();
        _keyManager.StageAccountSalt(userId, salt.Span);
        _ = _keyManager.ProvisionUserVaultDirectories(userId);
        byte[] tokHash = SHA256.HashData("test-invite-token"u8);
        _ = await controlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, inviteId, "Alex Rivera", salt, tokHash, 30, "en", now), ct).ConfigureAwait(false);
        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userId, salt, factory, _workspace.Clock, ct).ConfigureAwait(false);

        SqliteMedicalVaultRepository vaultRepo = new(factory);
        PatientProfile patient = await vaultRepo.UpsertPatientProfileAsync(
            userId,
            new PatientProfile(
                UuidV7.NewUuidV7(now.AddMilliseconds(2)), PatientRelationship.Self, "Alex Rivera", "Alex Rivera",
                [], SexAtBirth.Male, new DateOnly(1988, 4, 12), null, [], [], false, now, now, IsDemographicsConfirmed: true),
            ct).ConfigureAwait(false);
        return (userId, salt, patient, factory, controlRepo);
    }

    private static SeriesDataPoint MakePt(
        string suffix,
        DateOnly date,
        decimal val,
        string unit,
        decimal? lo,
        decimal? hi,
        string method = "methodless_or_standard") =>
        new(
            $"obs:01950000-0000-7000-8000-00000000000{suffix}",
            date,
            new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            val,
            unit,
            string.Empty,
            lo,
            hi,
            method);
}
