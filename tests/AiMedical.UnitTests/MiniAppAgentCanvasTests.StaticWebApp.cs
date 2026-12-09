using System.Text.Json;
using System.Xml.Linq;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.MiniApp;
using AiMedical.Bot.Host.MiniApp.Projectors;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Domain.Ui;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed partial class MiniAppAgentCanvasTests
{
    [Fact]
    [Trait("Tier", "Unit")]
    public void TelegramBotClientAdapter_MapUpdate_MapsWebAppDataAndButtonText_AndValidatesReplyKeyboardButton()
    {
        const string updateJson = """
            {
              "update_id": 91042,
              "message": {
                "message_id": 505,
                "date": 1764930000,
                "message_thread_id": 12,
                "chat": { "id": 777001, "type": "private" },
                "from": { "id": 777001, "is_bot": false, "first_name": "Eva", "language_code": "en" },
                "web_app_data": {
                  "button_text": "Open Intake Form",
                  "data": "{\"v\":1,\"sid\":\"019396b2-0000-7000-8000-000000000001\",\"nonce\":\"abc123\",\"kind\":\"form_submitted\",\"payload\":{}}"
                }
              }
            }
            """;

        Update? rawUpdate = JsonSerializer.Deserialize<Update>(updateJson, JsonBotAPI.Options);
        Assert.NotNull(rawUpdate);

        BotInboundUpdate? mapped = TelegramBotClientAdapter.MapUpdate(rawUpdate);
        Assert.NotNull(mapped);
        Assert.Equal(91042, mapped.UpdateId);
        Assert.Equal(777001L, mapped.ChatId);
        Assert.Equal(12, mapped.MessageThreadId);
        Assert.True(mapped.IsPrivateChat);
        Assert.Equal("Open Intake Form", mapped.WebAppButtonText);
        Assert.Contains("\"kind\":\"form_submitted\"", mapped.WebAppDataJson, StringComparison.Ordinal);

        _ = Assert.Throws<ArgumentException>(() => new BotWebAppKeyboardButton("Open", "http://insecure.example/#p=123"));
        var validBtn = new BotWebAppKeyboardButton("Open Companion", "https://miniapp.example/#p=abc");
        KeyboardButton tgBtn = KeyboardButton.WithWebApp(validBtn.Text, new WebAppInfo { Url = validBtn.WebAppUrl });
        var replyMarkup = new ReplyKeyboardMarkup([[tgBtn]]) { ResizeKeyboard = true, OneTimeKeyboard = true };
        Assert.True(replyMarkup.ResizeKeyboard);
        Assert.True(replyMarkup.OneTimeKeyboard);
        Assert.Equal("https://miniapp.example/#p=abc", replyMarkup.Keyboard.Single().Single().WebApp?.Url);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void StaticMiniAppAssets_AndDigitalOceanAppYaml_EnforceZeroComputeZeroFetchZeroInnerHtmlAndBootOrdering()
    {
        string repoRoot = LocateRepositoryRoot();
        string appYaml = File.ReadAllText(Path.Combine(repoRoot, "deploy", "digitalocean", "app.yaml"));
        Assert.Contains("static_sites:", appYaml, StringComparison.Ordinal);
        Assert.DoesNotContain("services:", appYaml, StringComparison.Ordinal);
        Assert.DoesNotContain("workers:", appYaml, StringComparison.Ordinal);
        Assert.DoesNotContain("databases:", appYaml, StringComparison.Ordinal);
        Assert.DoesNotContain("connect-src", appYaml, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", appYaml, StringComparison.Ordinal);
        Assert.Contains("no-referrer", appYaml, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(repoRoot, "Dockerfile.relay")));
        Assert.False(Directory.Exists(Path.Combine(repoRoot, "src", "AiMedical.MiniApp.Relay")));

        string miniRoot = Path.Combine(repoRoot, "web", "miniapp");
        Assert.False(File.Exists(Path.Combine(miniRoot, "assets", "crypto.js")));

        string indexHtml = File.ReadAllText(Path.Combine(miniRoot, "index.html"));
        int bootIdx = indexHtml.IndexOf("/assets/boot.js", StringComparison.Ordinal);
        int tgIdx = indexHtml.IndexOf("/assets/telegram-web-app.js", StringComparison.Ordinal);
        int appIdx = indexHtml.IndexOf("/assets/app.js", StringComparison.Ordinal);
        Assert.True(bootIdx > 0 && bootIdx < tgIdx && tgIdx < appIdx);

        foreach (string jsFile in Directory.GetFiles(Path.Combine(miniRoot, "assets"), "*.js"))
        {
            string js = File.ReadAllText(jsFile);
            Assert.DoesNotContain("fetch(", js, StringComparison.Ordinal);
            Assert.DoesNotContain("XMLHttpRequest", js, StringComparison.Ordinal);
            Assert.DoesNotContain("innerHTML", js, StringComparison.Ordinal);
            Assert.DoesNotContain("insertAdjacentHTML", js, StringComparison.Ordinal);
        }

        string appJs = File.ReadAllText(Path.Combine(miniRoot, "assets", "app.js"));
        Assert.Contains("sendData(", appJs, StringComparison.Ordinal);
        Assert.Contains("DeviceStorage", appJs, StringComparison.Ordinal);
        Assert.DoesNotContain("workout_session_tracker", appJs, StringComparison.Ordinal);

        string[] svgFiles = Directory.GetFiles(Path.Combine(miniRoot, "svg"), "*.svg", SearchOption.AllDirectories);
        Assert.True(svgFiles.Length >= 2);
        foreach (string svgPath in svgFiles)
        {
            string svgText = File.ReadAllText(svgPath);
            Assert.DoesNotContain("<script", svgText, StringComparison.OrdinalIgnoreCase);
            _ = XDocument.Parse(svgText);
        }
    }

    [Fact]
    [Trait("Tier", "Integration")]
    public async Task BotUpdateDispatcher_RejectsForgedNonce_WrongPatient_WrongCompartment_AndReplay_WithAuditEvents_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, _, PatientProfile selfPatient, SqlCipherConnectionFactory factory, SqliteControlPlaneRepository controlRepo) =
            await ProvisionMiniAppTestVaultAsync(ct).ConfigureAwait(true);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        SqliteMedicalVaultRepository vaultRepo = new(factory);
        PatientProfile childPatient = await vaultRepo.UpsertPatientProfileAsync(
            userId,
            new PatientProfile(
                UuidV7.NewUuidV7(now.AddSeconds(1)), PatientRelationship.Child, "Leo Novak", "Leo Novak",
                [], SexAtBirth.Male, new DateOnly(2020, 4, 10), null, [], [], false, now, now, IsDemographicsConfirmed: true),
            ct).ConfigureAwait(true);

        await BindTestForumRoutesAsync(controlRepo, userId, selfPatient.PatientId, childPatient.PatientId, isSecondChild: true, now, ct)
            .ConfigureAwait(true);

        var miniOpts = new MiniAppOptions { PublicBaseUrl = "https://miniapp.example" };
        using DisposableHostGraph graph = new(_keyManager, factory, _workspace.Clock, miniAppOptions: miniOpts);
        SqliteUiSessionRepository uiRepo = new(factory, controlRepo, _workspace.Clock);
        SqliteBackgroundJobRepository jobRepo = new(factory, controlRepo, _workspace.Clock);

        Guid jobId = await CreateParkedIntakeJobWithTriageCheckpointAsync(userId, selfPatient.PatientId, jobRepo, now, ct).ConfigureAwait(true);
        UiSessionRecord session = await CreateTestUiSessionAsync(
            uiRepo, userId, selfPatient.PatientId, UiSurfaceMode.Collect, UiPrimaryKind.IntakeForm, TopicPurpose.Clinical, now, parentJobId: jobId, ct: ct)
            .ConfigureAwait(true);

        object validPayload = new { answers = new[] { new { fieldId = "severity_0_10", scaleValue = 6 } }, selectedBodyZones = Array.Empty<string>() };
        string forgedJson = BuildWebAppDataJson(session.UiSessionId, MiniAppFragmentCodec.MintSessionNonce(), "form_submitted", validPayload);
        string validJson = BuildWebAppDataJson(session.UiSessionId, session.SessionNonce, "form_submitted", validPayload);

        await DispatchWebAppDataAsync(graph, updateId: 101, threadId: 10, forgedJson, ct).ConfigureAwait(true);
        await DispatchWebAppDataAsync(graph, updateId: 103, threadId: 30, validJson, ct).ConfigureAwait(true);

        UiSessionRecord? stillPending = await uiRepo.GetByIdAsync(userId, session.UiSessionId, ct).ConfigureAwait(true);
        Assert.Equal(UiSessionStatus.AwaitingSubmission, stillPending?.Status);

        await DispatchWebAppDataAsync(graph, updateId: 104, threadId: 10, validJson, ct).ConfigureAwait(true);
        UiSessionRecord? resolved = await uiRepo.GetByIdAsync(userId, session.UiSessionId, ct).ConfigureAwait(true);
        Assert.Equal(UiSessionStatus.Completed, resolved?.Status);
        Assert.Contains(graph.Transport.SentTexts, static m => m.RemovedReplyKeyboard);

        int sentAfterAccept = graph.Transport.SentTexts.Count;
        await DispatchWebAppDataAsync(graph, updateId: 105, threadId: 10, validJson, ct).ConfigureAwait(true);
        Assert.Equal(sentAfterAccept, graph.Transport.SentTexts.Count);

        long rejectedAuditCount = await CountRejectedWebAppAuditEventsAsync(factory, ct).ConfigureAwait(true);
        Assert.True(rejectedAuditCount >= 3);
    }

    [Fact]
    [Trait("Tier", "Integration")]
    public async Task HitlEditableTable_OperatesEndToEnd_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (Guid userId, ReadOnlyMemory<byte> salt, PatientProfile selfPatient, SqlCipherConnectionFactory factory, SqliteControlPlaneRepository controlRepo) =
            await ProvisionMiniAppTestVaultAsync(ct).ConfigureAwait(true);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        await BindTestForumRoutesAsync(controlRepo, userId, selfPatient.PatientId, selfPatient.PatientId, isSecondChild: false, now, ct)
            .ConfigureAwait(true);

        var miniOpts = new MiniAppOptions { PublicBaseUrl = "https://miniapp.example" };
        using DisposableHostGraph graph = new(_keyManager, factory, _workspace.Clock, miniAppOptions: miniOpts);
        SqliteUiSessionRepository uiRepo = new(factory, controlRepo, _workspace.Clock);

        await VerifyHitlEditableTableEndToEndAsync(graph, uiRepo, factory, userId, salt, selfPatient, now.AddSeconds(5), ct).ConfigureAwait(true);
    }

    private static async Task VerifyHitlEditableTableEndToEndAsync(
        DisposableHostGraph graph,
        SqliteUiSessionRepository uiRepo,
        SqlCipherConnectionFactory factory,
        Guid userId,
        ReadOnlyMemory<byte> salt,
        PatientProfile patient,
        DateTimeOffset now,
        CancellationToken ct)
    {
        SqliteExtractionStagingRepository stagingRepo = new(factory, TimeProvider.System);
        Guid extractionId = UuidV7.NewUuidV7(now);
        var draft = new StagedExtractionDraftRecord(
            extractionId,
            patient.PatientId,
            null,
            "vision_table",
            "awaiting_user_confirmation",
            true,
            [new TableExtractedReadingDraft(1, 0, "Metabolic", "Glucose", "5.1", "mmol/L", "3.9-5.6", "", new DateOnly(2026, 12, 1))],
            [],
            now);
        await stagingRepo.StageDraftAsync(userId, salt, draft, ct).ConfigureAwait(false);

        UiSurfaceSpecDto? hitlSpec = HitlTableUiSurfaceProjector.TryProjectStagedDraft(
            draft, patient, expectedRevision: 1, hasHardDobQuarantine: false, locale: "en");
        Assert.NotNull(hitlSpec);

        UiSessionRecord hitlSession = await CreateCustomUiSessionAsync(
            uiRepo, userId, patient.PatientId, TopicPurpose.Clinical, threadId: 10, hitlSpec, extractionId, now.AddSeconds(1), ct)
            .ConfigureAwait(false);

        string confirmJson = BuildWebAppDataJson(
            hitlSession.UiSessionId,
            hitlSession.SessionNonce,
            "editable_table_confirmed",
            new
            {
                expectedRevision = 1,
                rows = new[]
                {
                    new
                    {
                        rowIndex = 0,
                        included = true,
                        nameText = "Glucose",
                        valueText = "5.4",
                        unitText = "mmol/L",
                        refRangeText = "3.9-5.6",
                        flagText = "",
                        sampleDateIso = "2026-12-01",
                    },
                },
            });

        await DispatchWebAppDataAsync(graph, updateId: 203, threadId: 10, confirmJson, ct).ConfigureAwait(false);
        Assert.Equal(UiSessionStatus.Completed, (await uiRepo.GetByIdAsync(userId, hitlSession.UiSessionId, ct).ConfigureAwait(false))?.Status);

        var exec = new PatientExecutionScope(userId, patient.PatientId, PatientRelationship.Self, 777001L, 10, patient.DateOfBirth, patient.SexAtBirth, "en", true);
        SqlitePatientClinicalScope clinicalScope = new(exec, factory);
        IReadOnlyList<ActiveSeriesObservationRecord> obs = await clinicalScope
            .QueryActiveSeriesObservationsAsync(null, null, null, 10, ct)
            .ConfigureAwait(false);
        Assert.Single(obs);
    }

    private static Task<UiSessionRecord> CreateCustomUiSessionAsync(
        SqliteUiSessionRepository repo,
        Guid userId,
        Guid patientId,
        TopicPurpose purpose,
        int threadId,
        UiSurfaceSpecDto spec,
        Guid? boundExtractionId,
        DateTimeOffset now,
        CancellationToken ct) =>
        repo.CreateSessionAsync(
            userId,
            new CreateUiSessionRequest(
                UiSessionId: UuidV7.NewUuidV7(now),
                PatientId: patientId,
                ParentJobId: null,
                BoundExtractionId: boundExtractionId,
                TelegramChatId: 777001L,
                MessageThreadId: threadId,
                TopicPurpose: purpose,
                Mode: spec.Mode,
                PrimaryKind: spec.PrimaryKind,
                SessionNonce: MiniAppFragmentCodec.MintSessionNonce(),
                SurfaceSpecJson: JsonSerializer.Serialize(spec),
                CurrentStateJson: "{}",
                InitialStatus: spec.Mode == UiSurfaceMode.Collect ? UiSessionStatus.AwaitingSubmission : UiSessionStatus.Active,
                CreatedAtUtc: now,
                ExpiresAtUtc: now.AddHours(24)),
            ct);

    private static async Task BindTestForumRoutesAsync(
        SqliteControlPlaneRepository controlRepo,
        Guid userId,
        Guid selfPatientId,
        Guid secondPatientId,
        bool isSecondChild,
        DateTimeOffset now,
        CancellationToken ct)
    {
        _ = await controlRepo.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(UuidV7.NewUuidV7(now.AddMilliseconds(10)), userId, 777001L, 10, selfPatientId, PatientRelationship.Self, TopicPurpose.Clinical, now), ct)
            .ConfigureAwait(false);
        if (isSecondChild)
        {
            _ = await controlRepo.UpsertTopicRouteAsync(
                new UpsertTopicRouteRequest(UuidV7.NewUuidV7(now.AddMilliseconds(12)), userId, 777001L, 30, secondPatientId, PatientRelationship.Child, TopicPurpose.Clinical, now), ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task<long> CountRejectedWebAppAuditEventsAsync(
        SqlCipherConnectionFactory factory,
        CancellationToken ct)
    {
        SqliteConnection conn = await factory.OpenControlConnectionAsync(ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM security_audit_events WHERE details_json LIKE '%mini_app_web_app_data%';";
            return (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }
    }

    private static Task DispatchWebAppDataAsync(
        DisposableHostGraph graph,
        int updateId,
        int threadId,
        string webAppDataJson,
        CancellationToken ct) =>
        graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(
                UpdateId: updateId,
                ChatId: 777001L,
                IsPrivateChat: true,
                SenderUserId: 777001L,
                MessageThreadId: threadId,
                MessageId: 1000 + updateId,
                SenderLanguageCode: "en",
                WebAppDataJson: webAppDataJson,
                WebAppButtonText: "Open Companion"),
            ct);

    private static string BuildWebAppDataJson(Guid sid, string nonce, string kind, object payload) =>
        JsonSerializer.Serialize(new
        {
            v = 1,
            sid = UuidV7.FormatCanonical(sid),
            nonce,
            kind,
            payload,
        });

    private static string LocateRepositoryRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AiMedical.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate AiMedical.slnx above AppContext.BaseDirectory.");
    }
}
