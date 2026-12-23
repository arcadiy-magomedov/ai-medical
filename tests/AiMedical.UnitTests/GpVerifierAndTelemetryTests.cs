using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Cli;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed class GpVerifierAndTelemetryTests : IDisposable
{
    private static readonly string[] _ferritinKeywords = ["ferritin"];
    private static readonly string[] _visit15Keywords = ["visit #15"];

    private readonly TempVaultWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    [Trait("Tier", "Integration")]
    public async Task GeneralPhysician_With15PdfsAndSchemaV3Series_PassesEntailmentGateOnPass1_AndRejectsFabricatedIds_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, PatientProfile patient, SqlitePatientClinicalScope scope, SqliteMedicalVaultRepository vaultRepo, AesGcmEncryptedBlobStore blobStore, VaultKeyManager km) =
            await ProvisionIsolatedClinicalScopeAsync(ct).ConfigureAwait(true);

        using (km)
        {
            IReadOnlyList<ClinicalDocumentRecord> seededDocs = await SeedFifteenVerifiedDocumentsAsync(
                userId, patient, vaultRepo, blobStore, ct).ConfigureAwait(true);
            ClinicalDocumentRecord fifteenthOldestDoc = seededDocs[^1];

            ActiveSeriesObservationRecord v3Ferritin = await SeedV3FerritinObservationAsync(scope, fifteenthOldestDoc.DocumentId, ct)
                .ConfigureAwait(true);

            var evidence = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
            string? capturedVerifierPrompt = null;
            using var transport = CreateV3AndFifteenPdfScriptedTransport(
                evidence, v3Ferritin.ObservationId, fifteenthOldestDoc.DocumentId, p => capturedVerifierPrompt = p);

            var orchestrator = new ClinicalHarnessOrchestrator(transport, evidence, _workspace.Clock, enableLlmVerifier: true);
            ClinicalTurnResultDto result = await orchestrator
                .ExecuteTurnAsync(scope, "Please review my ferritin series and my earliest iron clinic PDF.", ct: ct)
                .ConfigureAwait(true);

            Assert.True(result.FinalVerdict.IsApproved);
            Assert.False(result.UsedDeterministicSafeFallback);
            Assert.Equal(0, result.VerifierRevisionAttempts);
            Assert.Equal(3, result.Advice.Claims.Count);
            Assert.All(result.FinalVerdict.ClaimVerdicts, static cv => Assert.Equal(EntailmentOutcome.Entailed, cv.Verdict));

            AssertVerifierPromptIncludesV3StewardAndAllFifteenDocs(capturedVerifierPrompt, v3Ferritin.ObservationId, seededDocs, patient);
            AssertDeterministicGateStillBlocksFabricatedV3AndDocIds(transport, patient, v3Ferritin, seededDocs);
        }
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task DraftStreamSession_EmitsPeriodic12SecondElapsedPulsesDuringActiveStage_AndStopsBeforeDelivery_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var transport = new FakeTelegramBotTransport();
        using var coordinator = new DraftGenerationCoordinator(_workspace.Clock);

        DraftStreamSession draft = coordinator.StartDraftSession(transport, chatId: 8801L, messageThreadId: 0, ct);

        await using (draft.ConfigureAwait(false))
        {
            await draft.ReportStageAsync("General Physician: drafting structured clinical guidance...", ct).ConfigureAwait(true);
            Assert.Contains(transport.SentDrafts, static d => d.IsRich && string.Equals(d.Text, "*General Physician: drafting structured clinical guidance...*", StringComparison.Ordinal));

            await AdvanceClockAndAwaitDraftCountAsync(transport, TimeSpan.FromSeconds(12), minRichCount: 2, ct).ConfigureAwait(true);
            await AdvanceClockAndAwaitDraftCountAsync(transport, TimeSpan.FromSeconds(12), minRichCount: 3, ct).ConfigureAwait(true);

            Assert.Contains(transport.SentDrafts, static d => d.IsRich && d.CanStop && d.Text.Contains("(12s)", StringComparison.Ordinal));
            Assert.Contains(transport.SentDrafts, static d => d.IsRich && d.CanStop && d.Text.Contains("(24s)", StringComparison.Ordinal));
            foreach (var sent in transport.SentDrafts)
            {
                EmojiToneGuard.AssertZeroEmojis(sent.Text, "DraftStreamSessionPulse");
            }

            draft.EndProgress();
            int countAtDelivery = transport.SentDrafts.Count;
            await draft.ReportStageAsync("Late progress", ct).ConfigureAwait(true);
            _workspace.Clock.Advance(TimeSpan.FromSeconds(24));
            await Task.Delay(30, ct).ConfigureAwait(true);
            Assert.Equal(countAtDelivery, transport.SentDrafts.Count);
            Assert.False(draft.TurnToken.IsCancellationRequested);
        }
    }

    [Fact]
    [Trait("Tier", "Integration")]
    public async Task Telemetry_MeterListener_StructuredPhiFreeLogs_AndCliSummaryJson_ReportAccurateOperationalAndQualityMetrics_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var meterCapture = new InMemoryMeterCapture();
        using var logSink = new RecordingLoggerProvider();
        ServiceCollection logServices = new();
        logServices.AddLogging(b => b.SetMinimumLevel(LogLevel.Information));
        logServices.AddSingleton<ILoggerProvider>(logSink);
        using ServiceProvider logProvider = logServices.BuildServiceProvider();
        ILoggerFactory loggerFactory = logProvider.GetRequiredService<ILoggerFactory>();

        using VaultKeyManager km = new(_workspace.DataRoot);
        SqlCipherConnectionFactory factory = new(km);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        var botTransport = new FakeTelegramBotTransport();
        var evidence = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        int synthesisCallSeq = 0;
        using var agentTransport = CreateMultiOutcomeTelemetryTransport(evidence, _workspace.Clock, () => Interlocked.Increment(ref synthesisCallSeq));

        using (var graph = new DisposableHostGraph(km, factory, _workspace.Clock, botTransport, evidence, agentTransport, loggerFactory: loggerFactory))
        {
            (long chatId, int clinicalThreadId, AccountRecord account, PatientProfile self) =
                await OnboardSyntheticPatientForTelemetryAsync(km, graph, ct).ConfigureAwait(true);
            await ExerciseUploadsHitlClinicalAndTrainerTurnsAsync(graph, botTransport, chatId, clinicalThreadId, account, self, ct).ConfigureAwait(true);
        }

        AssertMeterListenerCapturedAllInstruments(meterCapture);
        AssertStructuredLogsArePresentAndPhiFree(logSink.Entries);
        await AssertControlDbAndCliTelemetrySummaryAsync(factory, ct).ConfigureAwait(true);
    }

    private async Task<(Guid UserId, PatientProfile Patient, SqlitePatientClinicalScope Scope, SqliteMedicalVaultRepository VaultRepo, AesGcmEncryptedBlobStore BlobStore, VaultKeyManager KeyManager)> ProvisionIsolatedClinicalScopeAsync(
        CancellationToken ct)
    {
        VaultKeyManager km = new(_workspace.DataRoot);
        SqlCipherConnectionFactory factory = new(km);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(false);
        SqliteControlPlaneRepository control = new(factory);
        SqliteMedicalVaultRepository vault = new(factory);
        AesGcmEncryptedBlobStore blobStore = new(km);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        Guid inviteId = UuidV7.NewUuidV7(now.AddMilliseconds(1));
        ReadOnlyMemory<byte> salt = VaultKeyManager.GenerateAccountSalt();
        km.StageAccountSalt(userId, salt.Span);
        _ = km.ProvisionUserVaultDirectories(userId);
        byte[] tokenHash = SHA256.HashData("gp-15-pdf-test-invite-token-value"u8);
        _ = await control.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, inviteId, "Elena Novakova", salt, tokenHash, 30, "en", now),
            ct).ConfigureAwait(false);

        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userId, salt, factory, _workspace.Clock, ct).ConfigureAwait(false);
        PatientProfile patient = await vault.UpsertPatientProfileAsync(
            userId,
            new PatientProfile(
                UuidV7.NewUuidV7(now.AddMilliseconds(2)), PatientRelationship.Self, "Elena Novakova", "Elena Novakova",
                [], SexAtBirth.Female, new DateOnly(1986, 7, 19), null, [], [], false, now, now, IsDemographicsConfirmed: true),
            ct).ConfigureAwait(false);

        PatientExecutionScope exec = new(userId, patient.PatientId, PatientRelationship.Self, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        return (userId, patient, new SqlitePatientClinicalScope(exec, factory, _workspace.Clock), vault, blobStore, km);
    }

    private async Task<IReadOnlyList<ClinicalDocumentRecord>> SeedFifteenVerifiedDocumentsAsync(
        Guid userId,
        PatientProfile patient,
        SqliteMedicalVaultRepository vaultRepo,
        AesGcmEncryptedBlobStore blobStore,
        CancellationToken ct)
    {
        List<ClinicalDocumentRecord> docs = new(15);
        DateTimeOffset newestUtc = _workspace.Clock.GetUtcNow();

        for (int i = 1; i <= 15; i++)
        {
            DateTimeOffset examUtc = newestUtc.AddDays(-i * 10);
            byte[] rawPayload = Encoding.UTF8.GetBytes($"%PDF-1.4 synthetic report #{i} for {patient.DisplayName} DOB 1986-07-19: iron panel review #{i}.");
            string sha = Convert.ToHexStringLower(SHA256.HashData(rawPayload));
            using MemoryStream ms = new(rawPayload, writable: false);
            EncryptedBlobDescriptor saved = await blobStore.SaveEncryptedAsync(
                new SaveEncryptedBlobRequest(userId, patient.PatientId, UuidV7.NewUuidV7(examUtc), sha, examUtc),
                ms,
                ct).ConfigureAwait(false);

            var doc = new ClinicalDocumentRecord(
                DocumentId: UuidV7.NewUuidV7(examUtc.AddMilliseconds(i)),
                PatientId: patient.PatientId,
                BlobId: saved.BlobId,
                BlobSha256Hex: sha,
                BlobRelativePath: saved.BlobRelativePath,
                BlobSizeBytes: saved.PlaintextSizeBytes,
                MimeType: "application/pdf",
                OriginalFilename: $"iron-clinic-visit-{i:D2}.pdf",
                DocumentKind: ClinicalDocumentKind.SpecialistConsult,
                VerificationState: DocumentVerificationState.Verified,
                LanguageTag: "en-US",
                SourceFacilityName: "Prague Hematology Clinic",
                SpecimenOrExamAtUtc: examUtc,
                ReportedAtUtc: examUtc,
                ExtractionModelId: "DeterministicPdfExtractor/v2",
                ExtractionConfidence: 0.96m,
                IdentityMatchMode: DocumentIdentityMatchMode.ExactMatch,
                ExtractedHeaderName: patient.DisplayName,
                ExtractedHeaderDob: patient.DateOfBirth,
                IngestedAtUtc: examUtc,
                ExtractedRedactedText: $"Outpatient hematology visit #{i}: oral iron tolerated without gastrointestinal distress.");
            await vaultRepo.CommitVerifiedDocumentWithObservationsAsync(userId, doc, [], ct).ConfigureAwait(false);
            docs.Add(doc);
        }

        return docs;
    }

    private async Task<ActiveSeriesObservationRecord> SeedV3FerritinObservationAsync(
        SqlitePatientClinicalScope scope,
        Guid sourceDocId,
        CancellationToken ct)
    {
        var engine = new StandardizationEngine(TerminologyBundle.Default);
        DateOnly obsDate = new(2026, 11, 15);
        StandardizedReadingResult standardized = engine.Standardize(
            new StandardizationDraftInput("Ferritin", "46", "ng/mL", "15-150", LocalDate: obsDate));
        Guid obsId = UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow());
        IReadOnlyList<ActiveSeriesObservationRecord> rows = await scope.AppendSeriesObservationsAsync(
        [
            new WriteSeriesObservationRequest(
                obsId,
                standardized,
                ObservationKind.Measurement,
                "lab_report",
                _workspace.Clock.GetUtcNow(),
                obsDate,
                SourceDocumentId: sourceDocId,
                SourcePageNumber: 1),
        ], ct).ConfigureAwait(false);
        return Assert.Single(rows);
    }

    private static ScriptedCopilotAgentTransport CreateV3AndFifteenPdfScriptedTransport(
        StaticBiomedicalEvidenceProvider evidence,
        Guid v3ObsId,
        Guid fifteenthDocId,
        Action<string> captureVerifierPrompt) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalConsultation)
            {
                _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "query_health_indicators",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["keywords"] = _ferritinKeywords, ["view"] = "raw" },
                    ct).ConfigureAwait(false);
                _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "query_clinical_documents",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["keywords"] = _visit15Keywords },
                    ct).ConfigureAwait(false);
                _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "search_biomedical_evidence",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["canonicalEnglishQuery"] = "ferritin iron stores guideline",
                        ["loincCodes"] = null,
                        ["rxCuis"] = null,
                        ["maxChunks"] = 4,
                    },
                    ct).ConfigureAwait(false);

                EvidenceChunk chunk = evidence.ConfiguredChunks[0];
                string v3Rid = ClinicalTurnLedger.FormatObservationRid(v3ObsId);
                string doc15Prov = ClinicalTurnLedger.FormatDocumentProvenanceId(fifteenthDocId);
                string doc15Rid = ClinicalTurnLedger.FormatDocumentRid(fifteenthDocId);
                return new GroundedClinicalAdviceDto(
                    DetectedLocale: "en",
                    EmergencyEscalationTriggered: false,
                    EmergencyEscalationBanner: null,
                    Claims:
                    [
                        new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Labs, ClinicalClaimKind.PatientObservation,
                            "Serum ferritin is 46 ng/mL within the adult reference interval.", [v3ObsId], [v3Rid], []),
                        new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Summary, ClinicalClaimKind.PatientObservation,
                            "Earlier hematology visit #15 documented good oral iron tolerance.", [], [doc15Prov, doc15Rid], []),
                        new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.ActionPlan, ClinicalClaimKind.GuidelineRecommendation,
                            "Continue longitudinal laboratory monitoring per clinical practice guidance.", [], [], [chunk.ChunkId],
                            Citations: [new EvidenceCitationDto(chunk.SourceId, chunk.ChunkId, chunk.Tier, chunk.CanonicalExternalId, chunk.Title)]),
                    ],
                    ClarifyingQuestions: [],
                    DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer("en", isPediatric: false));
            }

            if (req.Role == AgentRoleKind.ClinicalEntailmentVerifier)
            {
                captureVerifierPrompt(req.ScrubbedUserPrompt);
                return new EntailmentVerdictDto(VerdictDecision.Allow, true, true, true, true, [], []);
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidence, TimeProvider.System, ct).ConfigureAwait(false);
        });

    private static void AssertVerifierPromptIncludesV3StewardAndAllFifteenDocs(
        string? verifierPrompt,
        Guid v3ObsId,
        IReadOnlyList<ClinicalDocumentRecord> seededDocs,
        PatientProfile patient)
    {
        Assert.NotNull(verifierPrompt);
        string expectedObsRid = ClinicalTurnLedger.FormatObservationRid(v3ObsId);
        Assert.Contains("InTurnActiveSeriesObservations:", verifierPrompt, StringComparison.Ordinal);
        Assert.Contains(expectedObsRid, verifierPrompt, StringComparison.Ordinal);
        Assert.Contains("InTurnStewardVerifiedFacts:", verifierPrompt, StringComparison.Ordinal);
        Assert.Contains($"[{expectedObsRid}]", verifierPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain(patient.DisplayName, verifierPrompt, StringComparison.OrdinalIgnoreCase);

        foreach (ClinicalDocumentRecord doc in seededDocs)
        {
            Assert.Contains(ClinicalTurnLedger.FormatDocumentProvenanceId(doc.DocumentId), verifierPrompt, StringComparison.Ordinal);
            Assert.Contains(ClinicalTurnLedger.FormatDocumentRid(doc.DocumentId), verifierPrompt, StringComparison.Ordinal);
        }
    }

    private void AssertDeterministicGateStillBlocksFabricatedV3AndDocIds(
        ScriptedCopilotAgentTransport transport,
        PatientProfile patient,
        ActiveSeriesObservationRecord v3Ferritin,
        IReadOnlyList<ClinicalDocumentRecord> seededDocs)
    {
        var ledger = new ClinicalTurnLedger();
        ledger.RecordPatientProfile(patient);
        ledger.RecordActiveSeriesObservations([v3Ferritin]);
        ledger.RecordDocuments(seededDocs);

        var gate = new ClinicalEntailmentGate(transport, new LanguageMirroringService(), new LlmPromptPiiScrubber(), _workspace.Clock);
        Guid fabricatedObsId = UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow().AddMinutes(5));
        var badCandidate = new GroundedClinicalAdviceDto(
            DetectedLocale: "en",
            EmergencyEscalationTriggered: false,
            EmergencyEscalationBanner: null,
            Claims:
            [
                new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Labs, ClinicalClaimKind.PatientObservation,
                    "Fabricated observation test.", [fabricatedObsId], [$"obs:{fabricatedObsId:D}"], []),
            ],
            ClarifyingQuestions: [],
            DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer("en", isPediatric: false));

        ExactClinicalAge age = patient.GetCurrentAge(_workspace.Clock);
        ClinicalRedFlagDetectionResult noFlags = ClinicalRedFlagDetector.Detect("check ferritin", age, [], patient.DateOfBirth);
        EntailmentVerdictDto verdict = gate.EvaluateDeterministic(badCandidate, ledger, age, "en", noFlags, "check ferritin");
        Assert.False(verdict.IsApproved);
        Assert.Contains(verdict.RevisionDirectives, static d => string.Equals(d.DefectCode, "FABRICATED_OR_UNKNOWN_CITATION", StringComparison.Ordinal));
    }

    private async Task AdvanceClockAndAwaitDraftCountAsync(
        FakeTelegramBotTransport transport,
        TimeSpan step,
        int minRichCount,
        CancellationToken ct)
    {
        _workspace.Clock.Advance(step);
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (transport.SentDrafts.Count(static d => d.IsRich) >= minRichCount)
            {
                return;
            }

            await Task.Delay(15, ct).ConfigureAwait(false);
        }
    }

    private static ScriptedCopilotAgentTransport CreateMultiOutcomeTelemetryTransport(
        StaticBiomedicalEvidenceProvider evidence,
        TimeProvider clock,
        Func<int> nextSynthesisIndex) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalConsultation)
            {
                int seq = nextSynthesisIndex();
                _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "get_patient_clinical_snapshot",
                    new Dictionary<string, object?>(StringComparer.Ordinal),
                    ct).ConfigureAwait(false);
                _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(
                    req,
                    "search_biomedical_evidence",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["canonicalEnglishQuery"] = "hemoglobin clinical guideline",
                        ["loincCodes"] = null,
                        ["rxCuis"] = null,
                        ["maxChunks"] = 4,
                    },
                    ct).ConfigureAwait(false);
                EvidenceChunk chunk = evidence.ConfiguredChunks[0];
                string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer("en", isPediatric: false);

                // seq 1: pass-1 approved; seq 2: initial ungrounded -> seq 3: revised approved; seq 4 & 5: both ungrounded -> fallback.
                bool emitUngrounded = seq is 2 or 4 or 5;
                ClinicalClaimDto claim = emitUngrounded
                    ? new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Labs, ClinicalClaimKind.PatientObservation,
                        "Ungrounded claim without citations.", [], [], [])
                    : new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Labs, ClinicalClaimKind.GuidelineRecommendation,
                        "Renal and metabolic markers were evaluated against verified reference intervals.", [], [], [chunk.ChunkId],
                        Citations: [new EvidenceCitationDto(chunk.SourceId, chunk.ChunkId, chunk.Tier, chunk.CanonicalExternalId, chunk.Title)]);

                return new GroundedClinicalAdviceDto("en", false, null, [claim], [], disclaimer);
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidence, clock, ct).ConfigureAwait(false);
        });

    private async Task<(long ChatId, int ClinicalThreadId, AccountRecord Account, PatientProfile SelfPatient)> OnboardSyntheticPatientForTelemetryAsync(
        VaultKeyManager km,
        DisposableHostGraph graph,
        CancellationToken ct)
    {
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        Guid inviteId = UuidV7.NewUuidV7(now.AddMilliseconds(1));
        ReadOnlyMemory<byte> salt = VaultKeyManager.GenerateAccountSalt();

        km.StageAccountSalt(userId, salt.Span);
        _ = km.ProvisionUserVaultDirectories(userId);
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, inviteId, "secretpatient Marcus Vance", salt, invite.TokenSha256, 30, "en", now),
            ct).ConfigureAwait(false);

        const long chatId = 9450L;
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(1, chatId, true, chatId, 0, $"/start {invite.PlaintextToken}", SenderLanguageCode: "en"),
            ct: ct).ConfigureAwait(false);

        // Duplicate update id=1 to exercise duplicate metric branch.
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(1, chatId, true, chatId, 0, $"/start {invite.PlaintextToken}", SenderLanguageCode: "en"),
            ct: ct).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(2, chatId, true, chatId, 0, "My date of birth is 1985-03-14 and biological sex is male.", SenderLanguageCode: "en"),
            ct: ct).ConfigureAwait(false);

        var active = await graph.ControlRepo.GetActiveBindingAsync(chatId, chatId, ct).ConfigureAwait(false);
        Assert.NotNull(active);
        IReadOnlyList<TopicPatientRouteRecord> routes = await graph.ControlRepo
            .ListTopicRoutesByUserAsync(active.Value.Account.UserId, ct).ConfigureAwait(false);
        int clinicalThreadId = routes.First(static r => r.TopicPurpose == TopicPurpose.Clinical).MessageThreadId;

        IReadOnlyList<PatientProfile> household = await graph.VaultRepo
            .ListHouseholdPatientsAsync(active.Value.Account.UserId, includeArchived: false, ct).ConfigureAwait(false);
        PatientProfile self = Assert.Single(household);
        self = await graph.VaultRepo.ConfirmPatientDemographicsFromDocumentAsync(
            active.Value.Account.UserId, self.PatientId, new DateOnly(1985, 3, 14), "secretpatient Marcus Vance", now, ct).ConfigureAwait(false);

        return (chatId, clinicalThreadId, active.Value.Account, self);
    }

    private async Task ExerciseUploadsHitlClinicalAndTrainerTurnsAsync(
        DisposableHostGraph graph,
        FakeTelegramBotTransport botTransport,
        long chatId,
        int clinicalThreadId,
        AccountRecord account,
        PatientProfile self,
        CancellationToken ct)
    {
        byte[] matchingPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "en-US", "secretpatient Marcus Vance", new DateOnly(1985, 3, 14), null, "Metro Lab",
            _workspace.Clock.GetUtcNow(),
            [new SyntheticLabPdfRowSpec("Hemoglobin", "152", "g/L", "135 - 175", "N")],
            UseFlateCompression: false, EncodeStringsAsUtf16Hex: false)).ToArray();
        botTransport.RegisterDownloadableFile("file-ok-pdf", matchingPdf);
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(10, chatId, true, chatId, clinicalThreadId, null,
                DocumentAttachment: new BotDocumentAttachment("file-ok-pdf", "labs.pdf", "application/pdf", matchingPdf.Length)),
            ct: ct).ConfigureAwait(false);

        byte[] mismatchPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "en-US", "Stranger Person", new DateOnly(1999, 9, 9), null, "Metro Lab",
            _workspace.Clock.GetUtcNow(),
            [new SyntheticLabPdfRowSpec("Glucose", "5.0", "mmol/L", "3.9 - 5.6", "N")],
            UseFlateCompression: false, EncodeStringsAsUtf16Hex: false)).ToArray();
        botTransport.RegisterDownloadableFile("file-quarantine-pdf", mismatchPdf);
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(11, chatId, true, chatId, clinicalThreadId, null,
                DocumentAttachment: new BotDocumentAttachment("file-quarantine-pdf", "other.pdf", "application/pdf", mismatchPdf.Length)),
            ct: ct).ConfigureAwait(false);

        await ExerciseHitlDraftConfirmAndDiscardAsync(graph, chatId, clinicalThreadId, account, self, ct).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(14, chatId, true, chatId, clinicalThreadId, "Interpret my hemoglobin panel please."),
            ct: ct).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(15, chatId, true, chatId, clinicalThreadId, "Give me another summary of my markers."),
            ct: ct).ConfigureAwait(false);
    }

    private async Task ExerciseHitlDraftConfirmAndDiscardAsync(
        DisposableHostGraph graph,
        long chatId,
        int clinicalThreadId,
        AccountRecord account,
        PatientProfile self,
        CancellationToken ct)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        var confirmDraft = new StagedExtractionDraftRecord(
            UuidV7.NewUuidV7(now.AddSeconds(1)),
            self.PatientId,
            null,
            "vlm:page@v2",
            "awaiting_user_confirmation",
            true,
            [new TableExtractedReadingDraft(1, 0, "Lipids", "LDL Cholesterol", "96", "mg/dL", "<130", "")],
            [],
            now);
        var discardDraft = new StagedExtractionDraftRecord(
            UuidV7.NewUuidV7(now.AddSeconds(2)),
            self.PatientId,
            null,
            "vlm:page@v2",
            "awaiting_user_confirmation",
            true,
            [new TableExtractedReadingDraft(1, 0, "Chemistry", "Glucose", "5.2", "mmol/L", "3.9-5.6", "")],
            [],
            now);

        TelemetryPersistenceScope stageScope = AiMedicalTelemetry.BeginPersistenceScope(graph.ControlRepo, _workspace.Clock);
        await using (stageScope.ConfigureAwait(false))
        {
            _ = await graph.Dispatcher.StageAndSendHitlExtractionCardAsync(account, self, chatId, clinicalThreadId, confirmDraft, "en", ct).ConfigureAwait(false);
            _ = await graph.Dispatcher.StageAndSendHitlExtractionCardAsync(account, self, chatId, clinicalThreadId, discardDraft, "en", ct).ConfigureAwait(false);
        }

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(12, chatId, true, chatId, clinicalThreadId, null, CallbackQueryId: "cb-hitl-ok", CallbackData: $"hitl:ok:{confirmDraft.ExtractionId:D}"),
            ct: ct).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(13, chatId, true, chatId, clinicalThreadId, null, CallbackQueryId: "cb-hitl-drop", CallbackData: $"hitl:drop:{discardDraft.ExtractionId:D}"),
            ct: ct).ConfigureAwait(false);
    }

    private static void AssertMeterListenerCapturedAllInstruments(InMemoryMeterCapture capture)
    {
        Assert.True(capture.CountFor(AiMedicalTelemetry.TelegramUpdatesMetric) >= 6);
        Assert.True(capture.CountFor(AiMedicalTelemetry.TelegramTurnGateWaitMsMetric) >= 5);
        Assert.True(capture.CountFor(AiMedicalTelemetry.TelegramTurnDurationMsMetric) >= 5);
        Assert.Contains(capture.MeasurementsFor(AiMedicalTelemetry.TelegramFirstReplyMsMetric), static m =>
            m.Tags.Count == 1 && string.Equals(m.Tags["route"], "fallback", StringComparison.Ordinal));
        Assert.True(capture.CountFor(AiMedicalTelemetry.IngestionDocumentsMetric) >= 2);
        Assert.True(capture.CountFor(AiMedicalTelemetry.IngestionDurationMsMetric) >= 2);
        Assert.True(capture.CountFor(AiMedicalTelemetry.LlmStageCallsMetric) >= 5);
        Assert.True(capture.CountFor(AiMedicalTelemetry.LlmStageDurationMsMetric) >= 5);
        Assert.True(capture.CountFor(AiMedicalTelemetry.ToolExecutionsMetric) >= 2);
        Assert.True(capture.CountFor(AiMedicalTelemetry.ToolDurationMsMetric) >= 2);
        Assert.True(capture.CountFor(AiMedicalTelemetry.ClinicalGateVerdictsMetric) >= 3);
        Assert.True(capture.CountFor(AiMedicalTelemetry.ClinicalGateDefectsMetric) >= 1);
        Assert.True(capture.CountFor(AiMedicalTelemetry.ClaimGroundingRatioMetric) >= 3);
        Assert.True(capture.CountFor(AiMedicalTelemetry.HitlExtractionsMetric) >= 4);
        Assert.True(capture.CountFor(AiMedicalTelemetry.IdentityGuardMetric) >= 2);

        Assert.Contains(capture.MeasurementsFor(AiMedicalTelemetry.ClinicalGateVerdictsMetric), static m =>
            m.Tags.TryGetValue("final_outcome", out string? v) && string.Equals(v, AiMedicalTelemetry.OutcomeApprovedFirstPass, StringComparison.Ordinal));
        Assert.Contains(capture.MeasurementsFor(AiMedicalTelemetry.ClinicalGateVerdictsMetric), static m =>
            m.Tags.TryGetValue("final_outcome", out string? v) && string.Equals(v, AiMedicalTelemetry.OutcomeApprovedAfterRevision, StringComparison.Ordinal));
        Assert.Contains(capture.MeasurementsFor(AiMedicalTelemetry.ClinicalGateVerdictsMetric), static m =>
            m.Tags.TryGetValue("final_outcome", out string? v) && string.Equals(v, AiMedicalTelemetry.OutcomeDeterministicFallback, StringComparison.Ordinal));
    }

    private static void AssertStructuredLogsArePresentAndPhiFree(IReadOnlyList<CapturedLogEntry> entries)
    {
        Assert.Contains(entries, static e => e.EventId.Id == 2104 && e.Level == LogLevel.Information);
        Assert.Contains(entries, static e => e.EventId.Id == 2105 && e.Level == LogLevel.Information);
        Assert.Contains(entries, static e => e.EventId.Id == 2106 && e.Level == LogLevel.Information);
        Assert.Contains(entries, static e => e.EventId.Id == 4110 && e.Level == LogLevel.Information);
        Assert.Contains(entries, static e => e.EventId.Id == 4204 && e.Level == LogLevel.Information);

        foreach (CapturedLogEntry entry in entries)
        {
            Assert.DoesNotContain("secretpatient", entry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Marcus Vance", entry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("1985-03-14", entry.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task AssertControlDbAndCliTelemetrySummaryAsync(
        SqlCipherConnectionFactory factory,
        CancellationToken ct)
    {
        var controlRepo = new SqliteControlPlaneRepository(factory);
        IReadOnlyList<TelemetryEventRecord> stored = await controlRepo
            .ListTelemetryEventsSinceAsync(_workspace.Clock.GetUtcNow().AddHours(-24), ct).ConfigureAwait(false);
        Assert.NotEmpty(stored);
        foreach (TelemetryEventRecord row in stored)
        {
            string tagsJson = JsonSerializer.Serialize(row.Tags);
            Assert.DoesNotContain("secretpatient", tagsJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Marcus Vance", tagsJson, StringComparison.OrdinalIgnoreCase);
        }

        Dictionary<string, string?> env = _workspace.CreateCliEnvironment(includeDataRoot: true);
        using StringWriter jsonOut = new(CultureInfo.InvariantCulture);
        using StringWriter jsonErr = new(CultureInfo.InvariantCulture);
        int exitJson = await CliApplication.RunAsync(
            ["telemetry", "summary", "--hours", "24", "--json"],
            jsonOut,
            jsonErr,
            env,
            _workspace.Clock,
            cancellationToken: ct).ConfigureAwait(false);
        Assert.Equal(0, exitJson);

        using JsonDocument doc = JsonDocument.Parse(jsonOut.ToString().Trim());
        JsonElement root = doc.RootElement;
        AssertSummaryMetrics(root);

        using StringWriter humanOut = new(CultureInfo.InvariantCulture);
        using StringWriter humanErr = new(CultureInfo.InvariantCulture);
        int exitHuman = await CliApplication.RunAsync(
            ["telemetry", "summary", "--hours", "24"],
            humanOut,
            humanErr,
            env,
            _workspace.Clock,
            cancellationToken: ct).ConfigureAwait(false);
        Assert.Equal(0, exitHuman);
        Assert.Contains("Clinical gate:", humanOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("First reply (clinical_review): n=2", humanOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("Tool reliability:", humanOut.ToString(), StringComparison.Ordinal);
    }

    private static void AssertSummaryMetrics(JsonElement root)
    {
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(24, root.GetProperty("windowHours").GetInt32());
        Assert.True(root.GetProperty("turnLatencyMs").GetProperty("count").GetInt32() >= 5);
        JsonElement replies = root.GetProperty("firstReplyMsByRoute");
        Assert.Equal(2, replies.GetProperty("clinical_review").GetProperty("count").GetInt32());
        Assert.Equal(1, replies.GetProperty("fallback").GetProperty("count").GetInt32());

        JsonElement hitl = root.GetProperty("hitlExtractions");
        Assert.Equal(2, hitl.GetProperty("staged").GetInt32());
        Assert.Equal(1, hitl.GetProperty("confirmed").GetInt32());
        Assert.Equal(1, hitl.GetProperty("discarded").GetInt32());

        JsonElement clinicalGate = root.GetProperty("clinicalGate");
        Assert.Equal(3, clinicalGate.GetProperty("totalEvaluatedTurns").GetInt32());
        Assert.Equal(1, clinicalGate.GetProperty("approvedFirstPassCount").GetInt32());
        Assert.Equal(1, clinicalGate.GetProperty("approvedAfterRevisionCount").GetInt32());
        Assert.Equal(1, clinicalGate.GetProperty("deterministicFallbackCount").GetInt32());
        Assert.Equal(0.3333, clinicalGate.GetProperty("firstPassApprovalRate").GetDouble(), 3);
        Assert.Equal(0.5, clinicalGate.GetProperty("revisionRecoveryRate").GetDouble(), 3);
        Assert.Equal(0.3333, clinicalGate.GetProperty("fallbackRate").GetDouble(), 3);

        Assert.True(root.GetProperty("ingestionRoutes").GetArrayLength() >= 2);
        Assert.True(root.GetProperty("topDefectCodes").GetArrayLength() >= 1);
        Assert.True(root.GetProperty("tools").GetArrayLength() >= 2);

    }

    private sealed record CapturedMeasurement(string InstrumentName, double Value, IReadOnlyDictionary<string, string> Tags);

    private sealed class InMemoryMeterCapture : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<CapturedMeasurement> _items = new();

        public InMemoryMeterCapture()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (string.Equals(instrument.Meter.Name, AiMedicalTelemetry.Name, StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((inst, val, tags, _) => Record(inst.Name, val, tags));
            _listener.SetMeasurementEventCallback<double>((inst, val, tags, _) => Record(inst.Name, val, tags));
            _listener.Start();
        }

        public int CountFor(string instrumentName) =>
            _items.Count(m => string.Equals(m.InstrumentName, instrumentName, StringComparison.Ordinal));

        public List<CapturedMeasurement> MeasurementsFor(string instrumentName) =>
            _items.Where(m => string.Equals(m.InstrumentName, instrumentName, StringComparison.Ordinal)).ToList();

        public void Dispose() => _listener.Dispose();

        private void Record(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> kv in tags)
            {
                dict[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            _items.Enqueue(new CapturedMeasurement(name, value, dict));
        }
    }
}
