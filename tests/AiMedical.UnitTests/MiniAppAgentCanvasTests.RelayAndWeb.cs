using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.MiniApp;
using AiMedical.Bot.Host.MiniApp.Projectors;
using AiMedical.Bot.Host.MiniApp.Reducers;
using AiMedical.Bot.Host.MiniApp.Relay;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Security;
using AiMedical.Harness.Training;
using AiMedical.MiniApp.Relay;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Jint;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed partial class MiniAppAgentCanvasTests
{
    private static readonly string[] _acutePopWarningArray = ["acute_joint_pop_instability"];

    [Fact]
    [Trait("Tier", "Unit")]
    public void DeterministicProjectors_AndStaticMiniAppBundle_EnforceSafetyGateCspAndBootHashIsolation()
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        var exercise = new PrescribedExerciseDto(
            "romanian_deadlift", "Romanian Deadlift", "hinge", 3, 8, 10, 82.5m, 7.5m, 2, 120, "Neutral spine");
        var proposal = new TrainingRoutineProposalDto(
            UuidV7.NewUuidV7(now), UuidV7.NewUuidV7(now), "Strength Day A", now, 4,
            ExertionalRedFlagStopTriggered: false, null, ["Avoid deep lumbar flexion"],
            [new PrescribedWorkoutDayDto(1, "Day 1 — Hinge", [exercise])], ["prov-1"], [], "en");

        var blockedVerdict = new TrainerSafetyVerdictDto(VerdictDecision.Block, false, true, true, true, true, true, true, [], []);
        Assert.Null(WorkoutUiSurfaceProjector.TryProjectApprovedProposal(proposal, blockedVerdict, isPediatric: false));

        var allowVerdict = new TrainerSafetyVerdictDto(VerdictDecision.Allow, true, true, true, true, true, true, true, [], []);
        UiSurfaceSpecDto? projected = WorkoutUiSurfaceProjector.TryProjectApprovedProposal(proposal, allowVerdict, isPediatric: false);
        Assert.NotNull(projected);
        Assert.Equal("hinge", projected.WorkoutTracker!.Exercises[0].IllustrationSvgId);
        Assert.Equal("82.5", projected.WorkoutTracker.Exercises[0].Sets[0].TargetLoadKgText);

        var youthChart = new TrainingProgressionChartSpecDto(
            "goblet_squat", MovementPattern.Squat, "Youth Progress", "Submaximal", "Date", "Tonnage (kg)", "e1RM (kg)", "en",
            SuppressOneRepMaxCurve: true,
            [new TrainingProgressionPointDto(now, 640m, 95m, 32m, 10, null, 7m, false)]);
        UiSurfaceSpecDto youthChartSurface = ChartUiSurfaceProjector.ProjectTrainingProgressionChart(youthChart);
        Assert.Equal("640", youthChartSurface.TimeSeriesChart!.Points[0].ValueDecimalText);

        VerifyStaticMiniAppBundleAndBootJsHashIsolation();
    }

    [Fact]
    [Trait("Tier", "Integration")]
    public async Task ClinicalOrchestrator_StageCheckpointedIntakeParkAndResume_ShortCircuitsOnPostIntakeRedFlag_AndEnforcesRelayQuotas_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, _) =
            await ProvisionMiniAppTestVaultAsync(ct).ConfigureAwait(true);

        var exec = new PatientExecutionScope(userId, patient.PatientId, PatientRelationship.Self, 777001L, 0, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        SqlitePatientClinicalScope scope = new(exec, factory, _workspace.Clock);
        var evidence = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var intakeTransport = new IntakeRequestingTestTransport(evidence, _workspace.Clock);
        var orchestrator = new ClinicalHarnessOrchestrator(intakeTransport, evidence, _workspace.Clock);

        ClinicalTurnResultDto parked = await orchestrator
            .ExecuteTurnAsync(scope, "I noticed a mild rash on my arm", ct: ct)
            .ConfigureAwait(true);
        Assert.NotNull(parked.PendingIntakeForm);
        Assert.NotNull(parked.CheckpointedTriagePlan);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        var redFlagPayload = new ValidatedIntakePayloadDto(
            [new ValidatedIntakeAnswerItemDto("lip_tongue_swelling", IntakeQuestionCatalog.FeverCheck, IntakeFieldKind.TriStateBoolean, TriStateValue: TriStateAnswer.Yes)],
            []);
        var redFlagSub = new PatientIntakeSubmissionRecord(
            UuidV7.NewUuidV7(now), patient.PatientId, null, IntakeSubmissionSourceChannel.MiniAppForm, redFlagPayload, JsonSerializer.Serialize(redFlagPayload), now);

        int callsBeforeResume = intakeTransport.SynthesisCallCount;
        ClinicalTurnResultDto emergencyResumed = await orchestrator
            .ExecuteTurnAsync(
                scope,
                "I noticed a mild rash on my arm",
                elicitationBridge: null,
                knownPatientNames: null,
                SpecialistPersonaKind.GeneralPhysician,
                consultationBroker: null,
                progressSink: null,
                imageAttachments: null,
                miniAppIntakeBridge: null,
                resolvedIntakeSubmission: redFlagSub,
                checkpointedTriagePlan: parked.CheckpointedTriagePlan,
                ct: ct)
            .ConfigureAwait(true);

        Assert.True(emergencyResumed.Advice.EmergencyEscalationTriggered);
        Assert.Contains("RED_FLAG_ACUTE_ANGIOEDEMA_AIRWAY", emergencyResumed.RedFlags.TriggerCodes, StringComparer.Ordinal);
        Assert.Equal(callsBeforeResume, intakeTransport.SynthesisCallCount);

        VerifyGlobalMemoryAndMailboxCountQuotas();
    }

    [Fact]
    [Trait("Tier", "Integration")]
    public async Task EndToEndRelay_TwoPhaseHandshake_Unauthorized403_Backpressure429_EpochRepublish_ContiguousAck_AndRevoke_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile patient, SqlCipherConnectionFactory factory, SqliteControlPlaneRepository controlRepo) =
            await ProvisionMiniAppTestVaultAsync(ct).ConfigureAwait(true);

        WebApplication relayApp1 = await StartLoopbackRelayServerAsync(maxUnackedPerMailbox: 2, ct).ConfigureAwait(true);
        await using (relayApp1.ConfigureAwait(true))
        {
            string baseUrl1 = GetBoundLoopbackAddress(relayApp1);
            using var httpClient = new HttpClient { BaseAddress = new Uri(baseUrl1) };

            await VerifyRelaySecurityHeadersBodyCapAndStaticFilesAsync(httpClient, ct).ConfigureAwait(true);

            (RelayLongPollingBackgroundService poller, FakeTelegramBotTransport botTransport, SqliteUiSessionRepository uiRepo) =
                BuildHostPoller(factory, controlRepo, baseUrl1, httpClient);

            UiSurfaceSpecDto workoutSpec = BuildSampleApprovedWorkoutSurface(_workspace.Clock.GetUtcNow());
            (UiSessionRecord session, BotInlineButton btn) = await poller.ProvisionSessionAndCreateButtonAsync(
                userId, patient.PatientId, 777001L, 12, 0L, TopicPurpose.PersonalTrainer, workoutSpec, "Open Workout", ct: ct)
                .ConfigureAwait(true);
            Assert.StartsWith("https://miniapp.example/#m=", btn.WebAppUrl, StringComparison.Ordinal);

            string capHeader = E2eeMiniAppCryptoCodec.DeriveClientCapabilityTokenB64(session.MailboxId, session.BootKeyB64);

            await VerifyUnauthorizedForwarderGets403AndZeroPhiAsync(httpClient, poller, controlRepo, userId, session, capHeader, ct)
                .ConfigureAwait(true);

            UiSurfaceEnvelopeDto decryptedSurface = await VerifyAuthorizedPhase1And2HandshakeAsync(
                httpClient, poller, session, capHeader, ct).ConfigureAwait(true);
            Assert.Equal("Eva Novakova", decryptedSurface.HeaderBadge.PatientDisplayName);

            await VerifyBackpressure429AndPainSafetyHoldReducerAsync(
                httpClient, poller, botTransport, uiRepo, userId, session, capHeader, ct).ConfigureAwait(true);

            await VerifyEpochRepublishAndImmediateRevokeDeleteAsync(
                poller, controlRepo, factory, userId, session, capHeader, ct).ConfigureAwait(true);
        }
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task ContiguousRelayAckTracker_AndFourSlotSurfaceEviction_PreserveInvariants_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var tracker = new ContiguousRelayAckTracker();
        Assert.True(tracker.SyncEpoch("epoch-a"));
        tracker.MarkCompleted(1);
        tracker.MarkCompleted(3);
        Assert.Equal(1L, tracker.ContiguousAckSeq);

        tracker.MarkCompleted(2);
        Assert.Equal(3L, tracker.ContiguousAckSeq);

        Assert.True(tracker.SyncEpoch("epoch-b"));
        Assert.Equal(0L, tracker.ContiguousAckSeq);

        var store = new EphemeralRelayStore(new RelayServerOptions { HostPublishToken = SyntheticHostPublishToken }, _workspace.Clock);
        string mb = E2eeMiniAppCryptoCodec.MintMailboxId();
        string boot = E2eeMiniAppCryptoCodec.MintBootKeyB64();
        string cap = E2eeMiniAppCryptoCodec.DeriveClientCapabilityTokenB64(mb, boot);
        string capSha = E2eeMiniAppCryptoCodec.DeriveClientCapabilitySha256Hex(mb, boot);
        Assert.Equal(RelayStoreOutcome.Ok, store.ProvisionMailbox(mb, new RelayProvisionMailboxRequestDto(capSha, 600)).Outcome);

        string[] nonces = Enumerable.Range(0, 5).Select(_ => E2eeMiniAppCryptoCodec.MintLaunchNonceB64()).ToArray();
        foreach (string n in nonces)
        {
            var frame = new SurfaceFrameDto(1, "AAAAAAAAAAAAAAAA", "BBBBBBBBBBBBBBBBBBBBBBBB");
            Assert.Equal(RelayStoreOutcome.Ok, store.PublishSurfaceSlot(mb, n, new RelaySurfacePublishRequestDto(true, frame)));
        }

        (RelayStoreOutcome evictedFirst, _) = await store.WaitForSurfaceSlotAsync(mb, nonces[0], cap, 0, ct).ConfigureAwait(true);
        (RelayStoreOutcome retainedFifth, _) = await store.WaitForSurfaceSlotAsync(mb, nonces[4], cap, 0, ct).ConfigureAwait(true);
        Assert.Equal(RelayStoreOutcome.Pending, evictedFirst);
        Assert.Equal(RelayStoreOutcome.Ok, retainedFifth);
    }

    private static void VerifyStaticMiniAppBundleAndBootJsHashIsolation()
    {
        string repoRoot = TempVaultWorkspace.FindRepoRoot();
        string webRoot = Path.Combine(repoRoot, "web", "miniapp");
        string indexHtml = File.ReadAllText(Path.Combine(webRoot, "index.html"));
        string bootJs = File.ReadAllText(Path.Combine(webRoot, "assets", "boot.js"));
        string tgShimJs = File.ReadAllText(Path.Combine(webRoot, "assets", "telegram-web-app.js"));
        string appJs = File.ReadAllText(Path.Combine(webRoot, "assets", "app.js"));

        int bootIdx = indexHtml.IndexOf("/assets/boot.js", StringComparison.Ordinal);
        int tgIdx = indexHtml.IndexOf("/assets/telegram-web-app.js", StringComparison.Ordinal);
        Assert.True(bootIdx > 0 && bootIdx < tgIdx, "boot.js must load synchronously before telegram-web-app.js.");
        Assert.DoesNotContain("telegram.org", indexHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("innerHTML", appJs, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(webRoot, "svg", "anatomy", "adult.svg")));
        Assert.True(File.Exists(Path.Combine(webRoot, "svg", "anatomy", "pediatric.svg")));
        Assert.True(File.Exists(Path.Combine(webRoot, "svg", "exercises", "hinge.svg")));
        Assert.True(File.Exists(Path.Combine(repoRoot, "Dockerfile.relay")));
        Assert.True(File.Exists(Path.Combine(repoRoot, "deploy", "digitalocean", "app.yaml")));

        using var engine = new Engine();
        engine.Execute("""
            const sessionMap = {};
            globalThis.location = {
              pathname: "/",
              search: "",
              hash: "#m=mb_12345678901234567890&k=SUPER_SECRET_BOOT_KEY_43_CHARS_ABCDEFGHIJKL&tgWebAppData=query_id%3D1&tgWebAppVersion=8.0&tgWebAppPlatform=ios"
            };
            globalThis.history = {
              replaceState: function(_s, _t, newUrl) {
                const hashPos = newUrl.indexOf("#");
                globalThis.location.hash = hashPos >= 0 ? newUrl.slice(hashPos) : "";
              }
            };
            globalThis.sessionStorage = {
              getItem: function(k) { return Object.prototype.hasOwnProperty.call(sessionMap, k) ? sessionMap[k] : null; },
              setItem: function(k, v) { sessionMap[k] = String(v); }
            };
            globalThis.window = globalThis;
            """);
        engine.Execute(bootJs);
        engine.Execute(tgShimJs);

        string remainingHash = engine.Evaluate("globalThis.location.hash").AsString();
        string initParamsJson = engine.Evaluate("globalThis.sessionStorage.getItem('__telegram__initParams')").AsString();
        string extractedK = engine.Evaluate("globalThis.__aimedConsumeBootCredentials().k").AsString();
        bool secondConsumeNull = engine.Evaluate("globalThis.__aimedConsumeBootCredentials().k === null").AsBoolean();

        Assert.Equal("SUPER_SECRET_BOOT_KEY_43_CHARS_ABCDEFGHIJKL", extractedK);
        Assert.True(secondConsumeNull);
        Assert.DoesNotContain("SUPER_SECRET_BOOT_KEY", remainingHash, StringComparison.Ordinal);
        Assert.DoesNotContain("SUPER_SECRET_BOOT_KEY", initParamsJson, StringComparison.Ordinal);
        Assert.Contains("tgWebAppPlatform", initParamsJson, StringComparison.Ordinal);
    }

    private static async Task VerifyRelaySecurityHeadersBodyCapAndStaticFilesAsync(HttpClient client, CancellationToken ct)
    {
        using HttpResponseMessage indexResp = await client.GetAsync(new Uri("/", UriKind.Relative), ct).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, indexResp.StatusCode);
        string csp = string.Join(" ", indexResp.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.Equal("no-referrer", indexResp.Headers.GetValues("Referrer-Policy").Single());

        string oversizedJson = "{\"pad\":\"" + new string('x', 70_000) + "\"}";
        using var oversizedContent = new StringContent(oversizedJson, Encoding.UTF8, "application/json");
        using HttpResponseMessage tooLarge = await client
            .PostAsync(new Uri("/v1/mailboxes/testmailbox123456789012/open", UriKind.Relative), oversizedContent, ct)
            .ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
    }

    private async Task VerifyUnauthorizedForwarderGets403AndZeroPhiAsync(
        HttpClient client,
        RelayLongPollingBackgroundService poller,
        SqliteControlPlaneRepository controlRepo,
        Guid userId,
        UiSessionRecord session,
        string capHeader,
        CancellationToken ct)
    {
        string attackerLaunch = E2eeMiniAppCryptoCodec.MintLaunchNonceB64();
        using var preOpenGet = new HttpRequestMessage(HttpMethod.Get, $"/v1/mailboxes/{session.MailboxId}/surface/{attackerLaunch}?waitSeconds=0");
        preOpenGet.Headers.Add("X-Client-Cap", capHeader);
        using HttpResponseMessage preResp = await client.SendAsync(preOpenGet, ct).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.NoContent, preResp.StatusCode);

        string attackerInitData = BuildSignedTelegramInitData(TestConstants.GuardSafeTelegramBotToken, 999888777L, _workspace.Clock.GetUtcNow());
        OpenFrameDto attackerOpen = E2eeMiniAppCryptoCodec.EncryptOpenFrame(
            session.MailboxId, session.BootKeyB64, attackerLaunch, new OpenFramePlaintextDto(attackerInitData));

        using var openReq = new HttpRequestMessage(HttpMethod.Post, $"/v1/mailboxes/{session.MailboxId}/open")
        {
            Content = JsonContent.Create(attackerOpen),
        };
        openReq.Headers.Add("X-Client-Cap", capHeader);
        using HttpResponseMessage openAccepted = await client.SendAsync(openReq, ct).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Accepted, openAccepted.StatusCode);

        _ = await poller.RunSinglePollCycleAsync(waitSecondsOverride: 0, ct: ct).ConfigureAwait(false);

        using var surfReq = new HttpRequestMessage(HttpMethod.Get, $"/v1/mailboxes/{session.MailboxId}/surface/{attackerLaunch}?waitSeconds=0");
        surfReq.Headers.Add("X-Client-Cap", capHeader);
        using HttpResponseMessage forbiddenResp = await client.SendAsync(surfReq, ct).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);
        string body = await forbiddenResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        Assert.DoesNotContain("Eva Novakova", body, StringComparison.Ordinal);
        _ = controlRepo;
        _ = userId;
    }

    private async Task<UiSurfaceEnvelopeDto> VerifyAuthorizedPhase1And2HandshakeAsync(
        HttpClient client,
        RelayLongPollingBackgroundService poller,
        UiSessionRecord session,
        string capHeader,
        CancellationToken ct)
    {
        string launchNonce = E2eeMiniAppCryptoCodec.MintLaunchNonceB64();
        string ownerInitData = BuildSignedTelegramInitData(TestConstants.GuardSafeTelegramBotToken, 777001L, _workspace.Clock.GetUtcNow());
        OpenFrameDto openFrame = E2eeMiniAppCryptoCodec.EncryptOpenFrame(
            session.MailboxId, session.BootKeyB64, launchNonce, new OpenFramePlaintextDto(ownerInitData));

        using var openReq = new HttpRequestMessage(HttpMethod.Post, $"/v1/mailboxes/{session.MailboxId}/open")
        {
            Content = JsonContent.Create(openFrame),
        };
        openReq.Headers.Add("X-Client-Cap", capHeader);
        _ = await client.SendAsync(openReq, ct).ConfigureAwait(false);

        _ = await poller.RunSinglePollCycleAsync(waitSecondsOverride: 0, ct: ct).ConfigureAwait(false);

        using var surfReq = new HttpRequestMessage(HttpMethod.Get, $"/v1/mailboxes/{session.MailboxId}/surface/{launchNonce}?waitSeconds=0");
        surfReq.Headers.Add("X-Client-Cap", capHeader);
        using HttpResponseMessage surfResp = await client.SendAsync(surfReq, ct).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, surfResp.StatusCode);

        SurfaceFrameDto? encryptedSurface = await surfResp.Content.ReadFromJsonAsync<SurfaceFrameDto>(cancellationToken: ct).ConfigureAwait(false);
        Assert.NotNull(encryptedSurface);
        return E2eeMiniAppCryptoCodec.DecryptSurfaceFrame(session.MailboxId, session.BootKeyB64, launchNonce, encryptedSurface);
    }

    private async Task VerifyBackpressure429AndPainSafetyHoldReducerAsync(
        HttpClient client,
        RelayLongPollingBackgroundService poller,
        FakeTelegramBotTransport botTransport,
        SqliteUiSessionRepository uiRepo,
        Guid userId,
        UiSessionRecord session,
        string capHeader,
        CancellationToken ct)
    {
        string initData = BuildSignedTelegramInitData(TestConstants.GuardSafeTelegramBotToken, 777001L, _workspace.Clock.GetUtcNow());
        JsonElement setDelta = JsonSerializer.SerializeToElement(new
        {
            exerciseCode = "romanian_deadlift",
            setOrder = 1,
            completed = true,
            actualReps = 10,
            actualLoadKgText = "80",
        });
        JsonElement painDelta = JsonSerializer.SerializeToElement(new
        {
            exerciseCode = "romanian_deadlift",
            setOrder = 2,
            painSeverity0To10 = 6,
            warningSymptoms = _acutePopWarningArray,
        });

        EventFrameDto ev1 = E2eeMiniAppCryptoCodec.EncryptEventFrame(session.MailboxId, session.BootKeyB64, 1, new EventFramePlaintextDto("workout_set_updated", setDelta, initData));
        EventFrameDto ev2 = E2eeMiniAppCryptoCodec.EncryptEventFrame(session.MailboxId, session.BootKeyB64, 2, new EventFramePlaintextDto("workout_pain_flagged", painDelta, initData));
        EventFrameDto ev3Overflow = E2eeMiniAppCryptoCodec.EncryptEventFrame(session.MailboxId, session.BootKeyB64, 3, new EventFramePlaintextDto("workout_set_updated", setDelta, initData));

        Assert.Equal(HttpStatusCode.Accepted, await PostClientEventAsync(client, session.MailboxId, capHeader, ev1, ct).ConfigureAwait(false));
        Assert.Equal(HttpStatusCode.Accepted, await PostClientEventAsync(client, session.MailboxId, capHeader, ev2, ct).ConfigureAwait(false));
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostClientEventAsync(client, session.MailboxId, capHeader, ev3Overflow, ct).ConfigureAwait(false));

        _ = await poller.RunSinglePollCycleAsync(waitSecondsOverride: 0, ct: ct).ConfigureAwait(false);
        UiSessionRecord? updated = await uiRepo.GetByIdAsync(userId, session.UiSessionId, ct).ConfigureAwait(false);
        Assert.NotNull(updated);
        Assert.Equal(2, updated.LastProcessedSeq);
        Assert.Equal(UiSessionStatus.SafetyHeld, updated.Status);
        Assert.Contains(botTransport.SentTexts, static m => m.Text.Contains("STOP ALL EXERCISE", StringComparison.Ordinal));
    }

    private async Task VerifyEpochRepublishAndImmediateRevokeDeleteAsync(
        RelayLongPollingBackgroundService poller,
        SqliteControlPlaneRepository controlRepo,
        SqlCipherConnectionFactory factory,
        Guid userId,
        UiSessionRecord session,
        string capHeader,
        CancellationToken ct)
    {
        WebApplication restartedRelay = await StartLoopbackRelayServerAsync(maxUnackedPerMailbox: 32, ct).ConfigureAwait(false);
        await using (restartedRelay.ConfigureAwait(false))
        {
            string baseUrl2 = GetBoundLoopbackAddress(restartedRelay);
            using var client2 = new HttpClient { BaseAddress = new Uri(baseUrl2) };
            (RelayLongPollingBackgroundService poller2, _, _) = BuildHostPoller(factory, controlRepo, baseUrl2, client2);

            _ = await poller2.RunSinglePollCycleAsync(waitSecondsOverride: 0, ct: ct).ConfigureAwait(false);

            using var checkBeforeRevoke = new HttpRequestMessage(HttpMethod.Get, $"/v1/mailboxes/{session.MailboxId}/receipt");
            checkBeforeRevoke.Headers.Add("X-Client-Cap", capHeader);
            using HttpResponseMessage aliveResp = await client2.SendAsync(checkBeforeRevoke, ct).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, aliveResp.StatusCode);

            _ = await controlRepo.UpdateAccountStatusAsync(userId, AccountStatus.Revoked, "test revoke", _workspace.Clock.GetUtcNow(), ct)
                .ConfigureAwait(false);
            _ = await poller2.RunSinglePollCycleAsync(waitSecondsOverride: 0, ct: ct).ConfigureAwait(false);

            using var checkAfterRevoke = new HttpRequestMessage(HttpMethod.Get, $"/v1/mailboxes/{session.MailboxId}/receipt");
            checkAfterRevoke.Headers.Add("X-Client-Cap", capHeader);
            using HttpResponseMessage deletedResp = await client2.SendAsync(checkAfterRevoke, ct).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.NotFound, deletedResp.StatusCode);
            _ = poller;
        }
    }

    private static async Task<HttpStatusCode> PostClientEventAsync(
        HttpClient client,
        string mailboxId,
        string capHeader,
        EventFrameDto frame,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/v1/mailboxes/{mailboxId}/events")
        {
            Content = JsonContent.Create(frame),
        };
        req.Headers.Add("X-Client-Cap", capHeader);
        using HttpResponseMessage resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        return resp.StatusCode;
    }

    private async Task<WebApplication> StartLoopbackRelayServerAsync(int maxUnackedPerMailbox, CancellationToken ct)
    {
        var opts = new RelayServerOptions
        {
            HostPublishToken = SyntheticHostPublishToken,
            MaxUnackedEventsPerMailbox = maxUnackedPerMailbox,
        };
        WebApplication app = RelayWebAppFactory.CreateApp(opts, timeProvider: _workspace.Clock, listenUrls: "http://127.0.0.1:0");
        await app.StartAsync(ct).ConfigureAwait(false);
        return app;
    }

    private static string GetBoundLoopbackAddress(WebApplication app)
    {
        IServer server = app.Services.GetRequiredService<IServer>();
        IServerAddressesFeature addresses = server.Features.Get<IServerAddressesFeature>()!;
        return addresses.Addresses.Single();
    }

    private (RelayLongPollingBackgroundService Poller, FakeTelegramBotTransport Transport, SqliteUiSessionRepository UiRepo) BuildHostPoller(
        SqlCipherConnectionFactory factory,
        SqliteControlPlaneRepository controlRepo,
        string relayBaseUrl,
        HttpClient httpClient)
    {
        var transport = new FakeTelegramBotTransport();
        var vaultRepo = new SqliteMedicalVaultRepository(factory);
        var uiRepo = new SqliteUiSessionRepository(factory, controlRepo, _workspace.Clock);
        var jobRepo = new SqliteBackgroundJobRepository(factory, controlRepo, _workspace.Clock);
        IOptions<TelegramOptions> tgOpts = Microsoft.Extensions.Options.Options.Create(new TelegramOptions
        {
            BotToken = TestConstants.GuardSafeTelegramBotToken,
            BotUsername = TestConstants.DefaultBotUsername,
        });
        IOptions<AiMedHostOptions> hostOpts = Microsoft.Extensions.Options.Options.Create(new AiMedHostOptions
        {
            DataRoot = _workspace.DataRoot,
            CopilotTelemetryDisabled = true,
        });
        IOptions<MiniAppOptions> miniOpts = Microsoft.Extensions.Options.Options.Create(new MiniAppOptions
        {
            Enabled = true,
            PublicBaseUrl = "https://miniapp.example",
            RelayBaseUrl = relayBaseUrl,
            HostPublishToken = SyntheticHostPublishToken,
            AllowLoopbackHttp = true,
            PollWaitSeconds = 1,
        });
        var redactor = new BotSecretRedactor(tgOpts.Value, miniAppOptions: miniOpts.Value);
        var relayClient = new HttpMiniAppRelayClient(httpClient, miniOpts, redactor);
        var reducer = new MiniAppSessionReducer(
            controlRepo, vaultRepo, uiRepo, jobRepo, factory, transport, relayClient, tgOpts, new LlmPromptPiiScrubber(), _workspace.Clock);
        var startupInit = new BotHostStartupInitializer(factory, hostOpts, _workspace.Clock);
        var poller = new RelayLongPollingBackgroundService(
            relayClient, reducer, uiRepo, controlRepo, factory, startupInit, miniOpts, redactor, _workspace.Clock);
        return (poller, transport, uiRepo);
    }

    private static UiSurfaceSpecDto BuildSampleApprovedWorkoutSurface(DateTimeOffset now)
    {
        var ex = new PrescribedExerciseDto("romanian_deadlift", "Romanian Deadlift", "hinge", 3, 8, 10, 80m, 7.5m, 2, 90, null);
        var proposal = new TrainingRoutineProposalDto(
            UuidV7.NewUuidV7(now), UuidV7.NewUuidV7(now), "Hinge Session", now, 1, false, null, [],
            [new PrescribedWorkoutDayDto(1, "Day 1", [ex])], ["prov-1"], [], "en");
        var verdict = new TrainerSafetyVerdictDto(VerdictDecision.Allow, true, true, true, true, true, true, true, [], []);
        return WorkoutUiSurfaceProjector.TryProjectApprovedProposal(proposal, verdict, isPediatric: false)!;
    }

    private void VerifyGlobalMemoryAndMailboxCountQuotas()
    {
        var tinyQuotaStore = new EphemeralRelayStore(
            new RelayServerOptions
            {
                HostPublishToken = SyntheticHostPublishToken,
                MaxActiveMailboxes = 1,
                MaxTotalMemoryBytes = 1024,
            },
            _workspace.Clock);

        string mb1 = E2eeMiniAppCryptoCodec.MintMailboxId();
        string mb2 = E2eeMiniAppCryptoCodec.MintMailboxId();
        string sha = new('c', 64);

        Assert.Equal(RelayStoreOutcome.Ok, tinyQuotaStore.ProvisionMailbox(mb1, new RelayProvisionMailboxRequestDto(sha, 300)).Outcome);
        Assert.Equal(RelayStoreOutcome.BackpressureQuotaExceeded, tinyQuotaStore.ProvisionMailbox(mb2, new RelayProvisionMailboxRequestDto(sha, 300)).Outcome);
        Assert.True(tinyQuotaStore.DeleteMailbox(mb1));
        Assert.Equal(0L, tinyQuotaStore.CurrentTotalMemoryBytes);
    }

    private sealed class IntakeRequestingTestTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider clock) : ICopilotAgentTransport, IDisposable
    {
        private static readonly string[] _requestedTemplates =
            [IntakeQuestionCatalog.SymptomOnset, IntakeQuestionCatalog.FeverCheck];

        private readonly ScriptedCopilotAgentTransport _inner =
            ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidenceProvider, clock);

        public int SynthesisCallCount { get; private set; }

        public async Task<TResponse> ExecuteStructuredTurnAsync<TResponse>(AgentTurnRequest request, CancellationToken ct)
            where TResponse : class
        {
            if (request.Role == AgentRoleKind.ClinicalTriageRouter)
            {
                AIFunction? intakeTool = request.AllowedTools
                    .FirstOrDefault(static t => string.Equals(t.Name, PresentIntakeFormToolBuilder.ToolName, StringComparison.Ordinal));
                if (intakeTool is not null)
                {
                    var args = new AIFunctionArguments(StringComparer.Ordinal)
                    {
                        ["templateIds"] = _requestedTemplates,
                    };
                    _ = await intakeTool.InvokeAsync(args, ct).ConfigureAwait(false);
                }
            }

            if (request.Role == AgentRoleKind.ClinicalSynthesis)
            {
                SynthesisCallCount++;
            }

            return await _inner.ExecuteStructuredTurnAsync<TResponse>(request, ct).ConfigureAwait(false);
        }

        public void Dispose() => _inner.Dispose();

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
