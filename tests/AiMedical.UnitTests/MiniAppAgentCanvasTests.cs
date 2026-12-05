using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.MiniApp;
using AiMedical.Bot.Host.MiniApp.Projectors;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.Standardization;
using AiMedical.ClinicalEngine.Terminology;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Domain.Ui;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Harness.Training;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed partial class MiniAppAgentCanvasTests : IDisposable
{
    private readonly TempVaultWorkspace _workspace = new();
    private readonly VaultKeyManager _keyManager;

    public MiniAppAgentCanvasTests()
    {
        _keyManager = new VaultKeyManager(_workspace.DataRoot);
    }

    public void Dispose()
    {
        _keyManager.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void IntakeQuestionCatalog_AndValidator_EnforceClosedTemplatesExactDecimalsAndUnansweredTriState()
    {
        DateOnly today = new(2026, 12, 5);
        _ = Assert.Throws<ArgumentException>(() =>
            IntakeQuestionCatalog.BuildCollectSurface(["prescribe_amoxicillin_500mg"], "en", isPediatric: false, today));

        UiSurfaceSpecDto pediatricCs = IntakeQuestionCatalog.BuildCollectSurface(
            [IntakeQuestionCatalog.SymptomOnset, IntakeQuestionCatalog.FeverCheck, IntakeQuestionCatalog.BodyMap],
            "cs",
            isPediatric: true,
            today);
        Assert.Equal(UiSurfaceMode.Collect, pediatricCs.Mode);
        Assert.Equal(BodySilhouetteKind.Pediatric, pediatricCs.BodyMapSelector?.Silhouette);

        var untouchedRaw = new RawIntakeSubmissionDto(
            Answers: [new RawIntakeFieldAnswerDto("body_temp_cel", DecimalValueText: "38.4")],
            SelectedBodyZones: ["face_perioral", "neck_anterior"]);
        IntakeSubmissionValidationResult valid = IntakeSubmissionValidator.Validate(pediatricCs, untouchedRaw, today);
        Assert.True(valid.IsValid);
        Assert.NotNull(valid.ValidatedPayload);

        ValidatedIntakeAnswerItemDto feverToggle = valid.ValidatedPayload.Answers.Single(
            static a => string.Equals(a.FieldId, "fever_present", StringComparison.Ordinal));
        Assert.Equal(TriStateAnswer.Unanswered, feverToggle.TriStateValue);

        ValidatedIntakeAnswerItemDto tempDec = valid.ValidatedPayload.Answers.Single(
            static a => string.Equals(a.FieldId, "body_temp_cel", StringComparison.Ordinal));
        Assert.Equal("38.4", tempDec.DecimalValueText);
        Assert.Equal("Cel", tempDec.CanonicalUcumUnit);

        var outOfBoundsRaw = new RawIntakeSubmissionDto(
            Answers: [new RawIntakeFieldAnswerDto("body_temp_cel", DecimalValueText: "46.5")],
            SelectedBodyZones: ["invalid_zone"]);
        IntakeSubmissionValidationResult invalid = IntakeSubmissionValidator.Validate(pediatricCs, outOfBoundsRaw, today);
        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.ErrorCodes, static c => c.StartsWith("DECIMAL_OUT_OF_BOUNDS:", StringComparison.Ordinal));
        Assert.Contains(invalid.ErrorCodes, static c => c.StartsWith("INVALID_BODY_ZONE:", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task PresentIntakeFormTool_EnforcesCatalogAllowlist_MaxOnePerTurn_AndZeroVerifierTools_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, _) =
            await ProvisionMiniAppTestVaultAsync(ct).ConfigureAwait(true);

        var exec = new PatientExecutionScope(userId, patient.PatientId, PatientRelationship.Self, 500L, 11, patient.DateOfBirth, patient.SexAtBirth, "ru", true);
        SqlitePatientClinicalScope scope = new(exec, factory, _workspace.Clock);
        var ctx = new ClinicalScopedToolContext(
            scope,
            new ClinicalTurnLedger(),
            new StaticBiomedicalEvidenceProvider(_workspace.Clock),
            new OutboundPhiQueryFirewall(),
            new LlmPromptPiiScrubber(),
            LlmPromptPiiScrubber.ExtractKnownPatientNames(patient),
            _workspace.Clock)
        {
            TargetLocale = "ru",
        };

        Assert.Empty(ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalEntailmentVerifier, ctx));
        AIFunction intakeTool = ClinicalScopedToolFactory
            .CreateToolsForRole(AgentRoleKind.ClinicalTriageRouter, ctx)
            .Single(static t => string.Equals(t.Name, PresentIntakeFormToolBuilder.ToolName, StringComparison.Ordinal));

        PresentIntakeFormToolResultDto badCall = await InvokeIntakeToolAsync(intakeTool, ["freehand_dosage_injection"], ct).ConfigureAwait(true);
        Assert.Equal("rejected_invalid_template_id", badCall.Status);
        Assert.Null(ctx.IntakeBudget.CapturedRequest);

        PresentIntakeFormToolResultDto firstCall = await InvokeIntakeToolAsync(
            intakeTool, [IntakeQuestionCatalog.SymptomOnset, IntakeQuestionCatalog.PruritusPain], ct).ConfigureAwait(true);
        Assert.Equal("awaiting_submission", firstCall.Status);
        Assert.NotNull(ctx.IntakeBudget.CapturedRequest);

        PresentIntakeFormToolResultDto secondCall = await InvokeIntakeToolAsync(
            intakeTool, [IntakeQuestionCatalog.BodyMap], ct).ConfigureAwait(true);
        Assert.Equal("rejected_max_one_per_turn", secondCall.Status);
        Assert.Equal("MAX_ONE_INTAKE_FORM_PER_TURN", secondCall.ErrorCode);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void EntailmentGate_AdmitsIntakeProvenanceStrictlyForPatientObservation_AndRedFlagDetectorReEvaluatesIntake()
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid subId = UuidV7.NewUuidV7(now);
        var payload = new ValidatedIntakePayloadDto(
            [
                new ValidatedIntakeAnswerItemDto("pruritus_0_10", IntakeQuestionCatalog.PruritusPain, IntakeFieldKind.ScaleZeroToTen, ScaleValue: 6),
                new ValidatedIntakeAnswerItemDto("fever_present", IntakeQuestionCatalog.FeverCheck, IntakeFieldKind.TriStateBoolean, TriStateValue: TriStateAnswer.No),
                new ValidatedIntakeAnswerItemDto("exposure_notes", IntakeQuestionCatalog.RecentExposuresTopicals, IntakeFieldKind.ShortText, TextValue: "Alex Rivera used new cleanser"),
            ],
            ["face_cheeks_forehead"]);
        var submission = new PatientIntakeSubmissionRecord(
            subId, UuidV7.NewUuidV7(now), null, IntakeSubmissionSourceChannel.MiniAppForm, payload, JsonSerializer.Serialize(payload), now);

        var scrubber = new LlmPromptPiiScrubber(["Alex Rivera"]);
        var ledger = new ClinicalTurnLedger();
        ledger.RecordIntakeSubmission(submission, scrubber, ["Alex Rivera"]);
        string? scrubbedNote = ledger.IntakeSubmissionsById[subId].Payload.Answers
            .Single(static a => string.Equals(a.FieldId, "exposure_notes", StringComparison.Ordinal))
            .TextValue;
        Assert.DoesNotContain("Alex Rivera", scrubbedNote, StringComparison.Ordinal);

        var evidence = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using ScriptedCopilotAgentTransport scriptedTransport = ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidence, _workspace.Clock);
        var gate = new ClinicalEntailmentGate(
            scriptedTransport,
            new LanguageMirroringService(),
            scrubber);
        ExactClinicalAge adultAge = ExactClinicalAge.FromBirthDate(new DateOnly(1990, 1, 1), now);
        ClinicalRedFlagDetectionResult noFlags = ClinicalRedFlagDetector.Detect("facial rash", payload, adultAge);
        Assert.False(noFlags.IsEmergencyTriggered);

        GroundedClinicalAdviceDto validPatientObsAdvice = BuildSingleClaimAdvice(
            now, ClinicalClaimKind.PatientObservation, [submission.ProvenanceId], "You reported a facial rash with 6 out of 10 itching and no fever.");
        Assert.True(gate.EvaluateDeterministic(validPatientObsAdvice, ledger, adultAge, "en", noFlags, "facial rash").IsApproved);

        GroundedClinicalAdviceDto invalidGuidelineAdvice = BuildSingleClaimAdvice(
            now, ClinicalClaimKind.GuidelineRecommendation, [submission.ProvenanceId], "Guidelines recommend topical therapy.");
        EntailmentVerdictDto blockedKind = gate.EvaluateDeterministic(invalidGuidelineAdvice, ledger, adultAge, "en", noFlags, "facial rash");
        Assert.False(blockedKind.IsApproved);
        Assert.Contains(
            blockedKind.RevisionDirectives,
            static d => string.Equals(d.DefectCode, "INTAKE_PROVENANCE_FORBIDDEN_FOR_CLAIM_KIND", StringComparison.Ordinal));

        ExactClinicalAge neonateAge = ExactClinicalAge.FromBirthDate(DateOnly.FromDateTime(now.UtcDateTime).AddDays(-35), now);
        var febrileInfantIntake = new ValidatedIntakePayloadDto(
            [new ValidatedIntakeAnswerItemDto("body_temp_cel", IntakeQuestionCatalog.FeverCheck, IntakeFieldKind.DecimalQuantity, DecimalValueText: "39.2", CanonicalUcumUnit: "Cel")],
            []);
        ClinicalRedFlagDetectionResult infantFlags = ClinicalRedFlagDetector.Detect("fussy baby", febrileInfantIntake, neonateAge);
        Assert.True(infantFlags.HasAcuteSymptomRedFlag);
        Assert.Contains("RED_FLAG_FEBRILE_INFANT_UNDER_90_DAYS", infantFlags.TriggerCodes, StringComparer.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Integration")]
    public async Task SqliteUiSessionRepository_EnforcesSingleWinnerCas_SessionNonceGuards_AndHardDobQuarantineBlock_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, ReadOnlyMemory<byte> salt, PatientProfile patient, SqlCipherConnectionFactory factory, SqliteControlPlaneRepository controlRepo) =
            await ProvisionMiniAppTestVaultAsync(ct).ConfigureAwait(true);

        SqliteUiSessionRepository uiRepo = new(factory, controlRepo, _workspace.Clock);
        SqliteBackgroundJobRepository jobRepo = new(factory, controlRepo, _workspace.Clock);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();

        Guid jobId = await CreateParkedIntakeJobWithTriageCheckpointAsync(userId, patient.PatientId, jobRepo, now, ct).ConfigureAwait(true);
        UiSessionRecord intakeSession = await CreateTestUiSessionAsync(
            uiRepo, userId, patient.PatientId, UiSurfaceMode.Collect, UiPrimaryKind.IntakeForm, TopicPurpose.Clinical, now, parentJobId: jobId, ct: ct)
            .ConfigureAwait(true);

        var payload = new ValidatedIntakePayloadDto(
            [new ValidatedIntakeAnswerItemDto("severity_0_10", IntakeQuestionCatalog.SeverityScale, IntakeFieldKind.ScaleZeroToTen, ScaleValue: 5)], []);

        IntakeResolutionResult forgedLose = await uiRepo.TryResolveIntakeSessionAtomicallyAsync(
            userId, patient.PatientId, intakeSession.UiSessionId, UiSessionStatus.Completed,
            IntakeSubmissionSourceChannel.MiniAppForm, payload, now.AddSeconds(1), ct,
            requiredSessionNonce: MiniAppFragmentCodec.MintSessionNonce(), requiredChatId: 777001L, requiredPurpose: TopicPurpose.Clinical)
            .ConfigureAwait(true);
        Assert.Equal(IntakeCasOutcome.NotFound, forgedLose.Outcome);

        IntakeResolutionResult winner = await uiRepo.TryResolveIntakeSessionAtomicallyAsync(
            userId, patient.PatientId, intakeSession.UiSessionId, UiSessionStatus.Completed,
            IntakeSubmissionSourceChannel.MiniAppForm, payload, now.AddSeconds(2), ct,
            requiredSessionNonce: intakeSession.SessionNonce, requiredChatId: 777001L, requiredPurpose: TopicPurpose.Clinical)
            .ConfigureAwait(true);
        IntakeResolutionResult loserChat = await uiRepo.TryResolveIntakeSessionAtomicallyAsync(
            userId, patient.PatientId, intakeSession.UiSessionId, UiSessionStatus.SupersededByChat,
            IntakeSubmissionSourceChannel.ChatFallback, payload, now.AddSeconds(3), ct).ConfigureAwait(true);

        Assert.Equal(IntakeCasOutcome.Won, winner.Outcome);
        Assert.NotNull(winner.PersistedSubmission);
        Assert.Equal(IntakeCasOutcome.AlreadyResolved, loserChat.Outcome);
        Assert.Null(loserChat.PersistedSubmission);

        BackgroundJobRecord? resumedJob = await jobRepo.GetJobByIdAsync(userId, jobId, ct).ConfigureAwait(true);
        Assert.NotNull(resumedJob);
        Assert.Equal(BackgroundJobStatus.Queued, resumedJob.JobStatus);
        Assert.Contains("dermatology_trichology", resumedJob.CheckpointJson, StringComparison.Ordinal);
        Assert.Contains(UuidV7.FormatCanonical(winner.PersistedSubmission.SubmissionId), resumedJob.CheckpointJson, StringComparison.Ordinal);

        await VerifyWebAppSessionTransitionGuardsAsync(uiRepo, userId, patient.PatientId, now, ct).ConfigureAwait(true);
        await VerifyHardDobQuarantineBlocksEditableTableCommitAsync(userId, salt, patient, factory, now, ct).ConfigureAwait(true);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void MiniAppFragmentCodec_PacksAndDecodesDeflateFragment_Enforces4096Limits_AndRedactsFragmentUrls()
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid sid = UuidV7.NewUuidV7(now);
        string nonce = MiniAppFragmentCodec.MintSessionNonce();
        UiSurfaceSpecDto spec = IntakeQuestionCatalog.BuildCollectSurface(
            [IntakeQuestionCatalog.SymptomOnset, IntakeQuestionCatalog.FeverCheck, IntakeQuestionCatalog.BodyMap],
            "en",
            isPediatric: false,
            DateOnly.FromDateTime(now.UtcDateTime));
        var header = new PatientHeaderBadgeDto("Eva Novakova", "34y", ClinicalMode.Adult, "GP", "en");
        var env = new UiSurfaceEnvelopeDto(sid, header, spec, "{}", UiSessionStatus.AwaitingSubmission);
        var fragment = new MiniAppFragmentPayloadDto(1, sid, nonce, env);

        Assert.True(MiniAppFragmentCodec.TryBuildLaunchUrl("https://miniapp.example", fragment, out string? launchUrl));
        Assert.NotNull(launchUrl);
        Assert.StartsWith("https://miniapp.example/#p=", launchUrl, StringComparison.Ordinal);
        Assert.True(launchUrl.Length <= MiniAppFragmentCodec.MaxLaunchUrlLength);

        string encodedP = launchUrl["https://miniapp.example/#p=".Length..];
        MiniAppFragmentPayloadDto decoded = MiniAppFragmentCodec.DecodeLaunchFragment(encodedP);
        Assert.Equal(sid, decoded.UiSessionId);
        Assert.Equal(nonce, decoded.SessionNonce);
        Assert.Equal(UiPrimaryKind.IntakeForm, decoded.Envelope.SurfaceSpec.PrimaryKind);

        string randomHighEntropy = Convert.ToBase64String(RandomNumberGenerator.GetBytes(3600));
        var oversizedFragment = fragment with { Envelope = env with { CurrentStateJson = JsonSerializer.Serialize(new { blob = randomHighEntropy }) } };
        Assert.False(MiniAppFragmentCodec.TryBuildLaunchUrl("https://miniapp.example", oversizedFragment, out _));

        string oversizedWebAppData = $"{{\"v\":1,\"sid\":\"{UuidV7.FormatCanonical(sid)}\",\"nonce\":\"{nonce}\",\"kind\":\"form_submitted\",\"payload\":{{\"pad\":\"{new string('x', 4200)}\"}}}}";
        Assert.False(MiniAppFragmentCodec.TryParseWebAppDataJson(oversizedWebAppData, out _, out string? overErr));
        Assert.Equal("web_app_data_exceeds_4096_bytes", overErr);

        var redactor = new BotSecretRedactor();
        string scrubbed = redactor.Redact($"Opening {launchUrl} for patient");
        Assert.DoesNotContain(encodedP, scrubbed, StringComparison.Ordinal);
        Assert.Contains("#p=[REDACTED]", scrubbed, StringComparison.Ordinal);
    }

    private static async Task<PresentIntakeFormToolResultDto> InvokeIntakeToolAsync(
        AIFunction tool,
        string[] templateIds,
        CancellationToken ct)
    {
        var args = new AIFunctionArguments(StringComparer.Ordinal)
        {
            ["templateIds"] = templateIds,
        };
        object? raw = await tool.InvokeAsync(args, ct).ConfigureAwait(false);
        return raw is JsonElement el
            ? JsonSerializer.Deserialize<PresentIntakeFormToolResultDto>(el.GetRawText(), tool.JsonSerializerOptions)!
            : Assert.IsType<PresentIntakeFormToolResultDto>(raw);
    }

    private static GroundedClinicalAdviceDto BuildSingleClaimAdvice(
        DateTimeOffset now,
        ClinicalClaimKind kind,
        IReadOnlyList<string> calcProvenanceIds,
        string statement) =>
        new(
            DetectedLocale: "en",
            EmergencyEscalationTriggered: false,
            EmergencyEscalationBanner: null,
            Claims:
            [
                new ClinicalClaimDto(
                    UuidV7.NewUuidV7(now),
                    ClinicalAdviceSection.Summary,
                    kind,
                    statement,
                    LabObservationIds: [],
                    CalculationProvenanceIds: calcProvenanceIds,
                    EvidenceChunkIds: []),
            ],
            ClarifyingQuestions: [],
            DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer("en", isPediatric: false));

    private static async Task<Guid> CreateParkedIntakeJobWithTriageCheckpointAsync(
        Guid userId,
        Guid patientId,
        SqliteBackgroundJobRepository jobRepo,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid jobId = UuidV7.NewUuidV7(now);
        _ = await jobRepo.EnqueueOrGetJobAsync(
            userId,
            new EnqueueBackgroundJobRequest(
                jobId, patientId, 81001L, 777001L, 777001L, 10, null, TopicPurpose.Clinical, null, 1L,
                BackgroundJobKind.ClinicalConsultation, "{\"text\":\"rash\"}", now),
            ct).ConfigureAwait(false);
        BackgroundJobRecord? claimed = await jobRepo.TryClaimJobAsync(userId, jobId, "w1", TimeSpan.FromMinutes(2), now, ct).ConfigureAwait(false);
        Assert.NotNull(claimed);

        string checkpoint = "{\"stage\":\"awaiting_intake\",\"triagePlan\":{\"selectedSpecialists\":[\"dermatology_trichology\"]}}";
        Assert.True(await jobRepo.TryParkAwaitingUserInputAsync(
            userId, jobId, claimed.LeaseGeneration, "awaiting_intake_submission", checkpoint, "{}", now.AddHours(2), now, ct).ConfigureAwait(false));
        return jobId;
    }

    private static async Task VerifyWebAppSessionTransitionGuardsAsync(
        SqliteUiSessionRepository uiRepo,
        Guid userId,
        Guid patientId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        UiSessionRecord tracker = await CreateTestUiSessionAsync(
            uiRepo, userId, patientId, UiSurfaceMode.DisplayAndTrack, UiPrimaryKind.WorkoutSessionTracker, TopicPurpose.PersonalTrainer, now, ct: ct)
            .ConfigureAwait(false);

        (WebAppSessionClaimOutcome badNonce, _) = await uiRepo.TryVerifyAndTransitionWebAppSessionAsync(
            userId, patientId, tracker.UiSessionId, MiniAppFragmentCodec.MintSessionNonce(), 777001L,
            TopicPurpose.PersonalTrainer, UiSessionStatus.Completed, "{\"done\":true}", now.AddSeconds(1), ct).ConfigureAwait(false);
        Assert.Equal(WebAppSessionClaimOutcome.InvalidNonce, badNonce);

        (WebAppSessionClaimOutcome wrongTopic, _) = await uiRepo.TryVerifyAndTransitionWebAppSessionAsync(
            userId, patientId, tracker.UiSessionId, tracker.SessionNonce, 777001L,
            TopicPurpose.Clinical, UiSessionStatus.Completed, "{\"done\":true}", now.AddSeconds(2), ct).ConfigureAwait(false);
        Assert.Equal(WebAppSessionClaimOutcome.WrongPatientOrCompartment, wrongTopic);

        (WebAppSessionClaimOutcome wrongPatient, _) = await uiRepo.TryVerifyAndTransitionWebAppSessionAsync(
            userId, UuidV7.NewUuidV7(now.AddSeconds(2)), tracker.UiSessionId, tracker.SessionNonce, 777001L,
            TopicPurpose.PersonalTrainer, UiSessionStatus.Completed, "{\"done\":true}", now.AddSeconds(2), ct).ConfigureAwait(false);
        Assert.Equal(WebAppSessionClaimOutcome.WrongPatientOrCompartment, wrongPatient);

        (WebAppSessionClaimOutcome accepted, UiSessionRecord? updated) = await uiRepo.TryVerifyAndTransitionWebAppSessionAsync(
            userId, patientId, tracker.UiSessionId, tracker.SessionNonce, 777001L,
            TopicPurpose.PersonalTrainer, UiSessionStatus.Completed, "{\"done\":true}", now.AddSeconds(3), ct).ConfigureAwait(false);
        Assert.Equal(WebAppSessionClaimOutcome.Accepted, accepted);
        Assert.Equal(UiSessionStatus.Completed, updated?.Status);

        (WebAppSessionClaimOutcome replay, _) = await uiRepo.TryVerifyAndTransitionWebAppSessionAsync(
            userId, patientId, tracker.UiSessionId, tracker.SessionNonce, 777001L,
            TopicPurpose.PersonalTrainer, UiSessionStatus.Completed, "{\"done\":true}", now.AddSeconds(4), ct).ConfigureAwait(false);
        Assert.Equal(WebAppSessionClaimOutcome.ExpiredOrAlreadyResolved, replay);
    }

    private static async Task VerifyHardDobQuarantineBlocksEditableTableCommitAsync(
        Guid userId,
        ReadOnlyMemory<byte> salt,
        PatientProfile patient,
        SqlCipherConnectionFactory factory,
        DateTimeOffset now,
        CancellationToken ct)
    {
        SqliteExtractionStagingRepository stagingRepo = new(factory, TimeProvider.System);
        Guid extractionId = UuidV7.NewUuidV7(now.AddSeconds(10));
        var draft = new StagedExtractionDraftRecord(
            extractionId,
            patient.PatientId,
            null,
            "vision_table",
            "awaiting_user_confirmation",
            true,
            [new TableExtractedReadingDraft(1, 0, "Panel", "Glucose", "5.2", "mmol/L", "3.9-5.6", "", new DateOnly(2026, 12, 1))],
            [],
            now);
        await stagingRepo.StageDraftAsync(userId, salt, draft, ct).ConfigureAwait(false);

        await InsertHardDobQuarantineRowAsync(factory, userId, salt, patient.PatientId, now, ct).ConfigureAwait(false);

        var exec = new PatientExecutionScope(userId, patient.PatientId, PatientRelationship.Self, 500L, 0, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        SqlitePatientClinicalScope clinicalScope = new(exec, factory);
        StandardizationEngine engine = new(TerminologyBundle.Default);
        EditableTableRowDto[] edited = [new EditableTableRowDto(0, true, "Glucose", "5.3", "mmol/L", "3.9-5.6", "", "2026-12-01")];

        (bool blockedAccepted, string? reason, int count) = await stagingRepo.ConfirmEditedTableRowsAsync(
            userId, salt, clinicalScope, patient.PatientId, extractionId, 1, edited, engine, new DateOnly(2026, 12, 1), ct)
            .ConfigureAwait(false);
        Assert.False(blockedAccepted);
        Assert.Equal("hard_dob_quarantine_unoverridable", reason);
        Assert.Equal(0, count);
    }

    private static async Task InsertHardDobQuarantineRowAsync(
        SqlCipherConnectionFactory factory,
        Guid userId,
        ReadOnlyMemory<byte> salt,
        Guid patientId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string blobId = UuidV7.FormatCanonical(UuidV7.NewUuidV7(now.AddSeconds(11)));
        SqliteConnection conn = await factory.OpenMedicalVaultConnectionAsync(userId, salt, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO document_intake_staging (
                    staging_id, uploaded_in_patient_id, suggested_patient_id, blob_id, blob_relative_path,
                    blob_sha256_hex, blob_size_bytes, original_filename, detected_language_tag,
                    mismatch_reason_code, staged_extraction_json, resolution_state, created_at_utc, expires_at_utc
                ) VALUES (
                    $stg, $pat, NULL, $blob, $path,
                    $sha, 128, 'lab.pdf', 'en',
                    'dob_mismatch_unknown_person', '{}', 'awaiting_user', $c, $e
                );
                """;
            cmd.Parameters.AddWithValue("$stg", UuidV7.FormatCanonical(UuidV7.NewUuidV7(now.AddSeconds(12))));
            cmd.Parameters.AddWithValue("$pat", UuidV7.FormatCanonical(patientId));
            cmd.Parameters.AddWithValue("$blob", blobId);
            cmd.Parameters.AddWithValue("$path", $"blobs/{blobId}.enc");
            cmd.Parameters.AddWithValue("$sha", new string('a', 64));
            cmd.Parameters.AddWithValue("$c", "2026-12-05T10:00:00.000Z");
            cmd.Parameters.AddWithValue("$e", "2026-12-06T10:00:00.000Z");
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static Task<UiSessionRecord> CreateTestUiSessionAsync(
        SqliteUiSessionRepository repo,
        Guid userId,
        Guid patientId,
        UiSurfaceMode mode,
        UiPrimaryKind kind,
        TopicPurpose purpose,
        DateTimeOffset now,
        Guid? parentJobId = null,
        CancellationToken ct = default)
    {
        UiSurfaceSpecDto spec = mode == UiSurfaceMode.Collect
            ? IntakeQuestionCatalog.BuildCollectSurface([IntakeQuestionCatalog.SeverityScale], "en", false, DateOnly.FromDateTime(now.UtcDateTime))
            : new UiSurfaceSpecDto(mode, kind, "Workout", "Finish");

        return repo.CreateSessionAsync(
            userId,
            new CreateUiSessionRequest(
                UuidV7.NewUuidV7(now.AddMilliseconds(5)),
                patientId,
                parentJobId,
                null,
                null,
                777001L,
                10,
                TopicPurpose: purpose,
                Mode: mode,
                PrimaryKind: kind,
                SessionNonce: MiniAppFragmentCodec.MintSessionNonce(),
                SurfaceSpecJson: JsonSerializer.Serialize(spec),
                CurrentStateJson: "{}",
                InitialStatus: mode == UiSurfaceMode.Collect ? UiSessionStatus.AwaitingSubmission : UiSessionStatus.Active,
                CreatedAtUtc: now,
                ExpiresAtUtc: now.AddHours(24)),
            ct);
    }

    private async Task<(Guid UserId, ReadOnlyMemory<byte> Salt, PatientProfile SelfPatient, SqlCipherConnectionFactory Factory, SqliteControlPlaneRepository ControlRepo)> ProvisionMiniAppTestVaultAsync(
        CancellationToken ct)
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
        byte[] tokHash = SHA256.HashData("miniapp-invite-token"u8);
        _ = await controlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, inviteId, "Eva Novakova", salt, tokHash, 30, "en", now), ct).ConfigureAwait(false);

        _ = await controlRepo.RedeemInviteAtomicallyAsync(
            tokHash, UuidV7.NewUuidV7(now.AddMilliseconds(2)), 777001L, 777001L, now, ct).ConfigureAwait(false);
        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userId, salt, factory, _workspace.Clock, ct).ConfigureAwait(false);

        SqliteMedicalVaultRepository vaultRepo = new(factory);
        PatientProfile patient = await vaultRepo.UpsertPatientProfileAsync(
            userId,
            new PatientProfile(
                UuidV7.NewUuidV7(now.AddMilliseconds(3)), PatientRelationship.Self, "Eva Novakova", "Eva Novakova",
                [], SexAtBirth.Female, new DateOnly(1992, 6, 15), null, [], [], false, now, now, IsDemographicsConfirmed: true),
            ct).ConfigureAwait(false);

        _ = await controlRepo.ActivateAccountOnboardingAsync(
            new ActivateAccountOnboardingRequest(
                UserId: userId,
                SelfPatientId: patient.PatientId,
                GeneralRouteId: UuidV7.NewUuidV7(now.AddMilliseconds(4)),
                TelegramChatId: 777001L,
                PreferredLanguageTag: "en",
                ActivatedAtUtc: now),
            ct).ConfigureAwait(false);

        return (userId, salt, patient, factory, controlRepo);
    }
}
