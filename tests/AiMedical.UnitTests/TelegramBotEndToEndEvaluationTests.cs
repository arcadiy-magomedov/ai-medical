using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Security;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

[Trait("Tier", "ClinicalEval")]
public sealed class TelegramBotEndToEndEvaluationTests : IDisposable
{
    private readonly TempVaultWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task NonPrivateGroupLeakTokenBurn_AndUnauthorizedPrivateSilentDrop_ProduceZeroOutboundCalls_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("sec04-sec06");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        GeneratedInviteToken leakedInvite = InviteTokenGenerator.Generate();
        Guid userId = UuidV7.NewUuidV7(now);
        await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Group Leak User", VaultKeyManager.GenerateAccountSalt(), leakedInvite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            1, -100987654L, IsPrivateChat: false, 4001L, 0, $"/start {leakedInvite.PlaintextToken}"), TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(0, graph.Transport.TotalOutboundInteractions);
        await AssertGroupLeakedInviteBurnedWithoutPlaintextTokenAsync(factory, userId, leakedInvite.PlaintextToken).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            2, 4001L, IsPrivateChat: true, 4001L, 0, $"/start {leakedInvite.PlaintextToken}"), TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(0, graph.Transport.TotalOutboundInteractions);

        await DispatchUnauthorizedPrivateFuzzUpdatesAsync(graph.Dispatcher, graph.Transport).ConfigureAwait(true);
        Assert.Equal(0, graph.Transport.TotalOutboundInteractions);
        Assert.Empty(graph.Transport.DownloadedFileIds);
    }

    private static async Task AssertGroupLeakedInviteBurnedWithoutPlaintextTokenAsync(
        SqlCipherConnectionFactory factory,
        Guid userId,
        string plaintextToken)
    {
        SqliteConnection controlConn = await factory.OpenControlConnectionAsync(CancellationToken.None).ConfigureAwait(false);
        await using (controlConn.ConfigureAwait(false))
        {
            using (SqliteCommand stateCmd = controlConn.CreateCommand())
            {
                stateCmd.CommandText = "SELECT invite_state, revocation_reason FROM onboarding_invites WHERE user_id = $uid;";
                stateCmd.Parameters.AddWithValue("$uid", UuidV7.FormatCanonical(userId));
                SqliteDataReader reader = await stateCmd.ExecuteReaderAsync().ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    Assert.True(await reader.ReadAsync().ConfigureAwait(false));
                    Assert.Equal("revoked_leaked_in_group", reader.GetString(0));
                    Assert.Equal("revoked_leaked_in_group", reader.GetString(1));
                }
            }

            using SqliteCommand auditCmd = controlConn.CreateCommand();
            auditCmd.CommandText = "SELECT count(*) FROM security_audit_events WHERE details_json LIKE $tok;";
            auditCmd.Parameters.AddWithValue("$tok", $"%{plaintextToken}%");
            Assert.Equal(0L, (long)(await auditCmd.ExecuteScalarAsync().ConfigureAwait(false) ?? 0L));
        }
    }

    private static async Task DispatchUnauthorizedPrivateFuzzUpdatesAsync(
        BotUpdateDispatcher dispatcher,
        FakeTelegramBotTransport transport)
    {
        transport.RegisterDownloadableFile("unauth-pdf", new byte[] { 0x25, 0x50, 0x44, 0x46 });
        BotInboundUpdate[] unauthorizedUpdates =
        [
            new(10, 999999L, true, 999999L, 0, Text: "Hello medical bot"),
            new(11, 999999L, true, 999999L, 0, Text: "/start"),
            new(12, 999999L, true, 999999L, 0, Text: "/start brute_force_guess_token"),
            new(13, 999999L, true, 999999L, 0, DocumentAttachment: new BotDocumentAttachment("unauth-pdf", "lab.pdf", "application/pdf", 4)),
            new(14, 999999L, true, 999999L, 0, DocumentAttachment: new BotDocumentAttachment("unauth-pdf", "scan.jpg", "image/jpeg", 4, IsPhotoAttachment: true)),
            new(15, 999999L, true, 999999L, 0, CallbackQueryId: "cb-unauth", CallbackData: "onb:sex:m"),
        ];

        foreach (BotInboundUpdate update in unauthorizedUpdates)
        {
            await dispatcher.DispatchUpdateAsync(update).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task Onboarding_DependantTopic_TrainerTopic_AndTrainerPdfRefusalAcrossEnRuCs_Enforced_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("topics-trni06");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        (Guid userId, _, int evaClinicalThreadId, int selfTrainerThreadId) = await ProvisionHouseholdAndTrainerTopicsAsync(graph).ConfigureAwait(true);
        Assert.True(evaClinicalThreadId > 0 && selfTrainerThreadId > 0);

        // Idempotent repeated /trainer start creates ZERO duplicate Forum Topics
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(9, 7001L, true, 7001L, 0, "/trainer start"), TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(2, graph.Transport.CreatedForumTopics.Count);

        await VerifyTrainerPdfRefusalAcrossLocalesAsync(graph, keyManager, userId, selfTrainerThreadId).ConfigureAwait(true);
    }

    [Fact]
    public async Task HardDobMismatchBlock_QuarantinesConflictingCzechPdf_ForbidsImportAnyway_AndReroutesToChild_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("hard-dob-block");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        (Guid userId, Guid selfPatientId, int evaClinicalThreadId, _) = await ProvisionHouseholdAndTrainerTopicsAsync(graph).ConfigureAwait(true);

        ReadOnlyMemory<byte> conflictingCzechPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "cs-CZ", "Eva Nováková", new DateOnly(2019, 8, 20), "195820/0000", "Syntetická Dětská Laboratoř Praha",
            _workspace.Clock.GetUtcNow().AddDays(-1), [new SyntheticLabPdfRowSpec("Alkalická fosfatáza", "4,80", "ukat/L", "2,37 - 5,58")]));
        graph.Transport.RegisterDownloadableFile("dob-mismatch-pdf", conflictingCzechPdf);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            40, 7001L, true, 7001L, 0, DocumentAttachment: new BotDocumentAttachment("dob-mismatch-pdf", "eva_alp.pdf", "application/pdf", conflictingCzechPdf.Length)),
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        SentBotTextRecord quarantinePrompt = graph.Transport.SentTexts[^1];
        BotInlineButton[] buttons = quarantinePrompt.InlineKeyboard!.SelectMany(static r => r).ToArray();
        Assert.Equal(3, buttons.Length);
        Assert.Contains(buttons, b => b.CallbackData.EndsWith(":route", StringComparison.Ordinal));
        Assert.Contains(buttons, b => b.CallbackData.EndsWith(":newdep", StringComparison.Ordinal));
        Assert.Contains(buttons, b => b.CallbackData.EndsWith(":discard", StringComparison.Ordinal));
        Assert.DoesNotContain(buttons, b => b.Text.Contains("Import Anyway", StringComparison.OrdinalIgnoreCase)
            || b.CallbackData.EndsWith(":alias", StringComparison.Ordinal)
            || b.CallbackData.EndsWith(":nohdr", StringComparison.Ordinal));

        await VerifyForgedForceImportRejectedAndRerouteSucceedsAsync(graph, factory, userId, selfPatientId, evaClinicalThreadId, quarantinePrompt.MessageId, buttons).ConfigureAwait(true);
    }

    private async Task<(Guid UserId, Guid SelfPatientId, int EvaClinicalThreadId, int SelfTrainerThreadId)> ProvisionHouseholdAndTrainerTopicsAsync(
        DisposableHostGraph graph)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Jan Novák", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, 7001L, true, 7001L, 0, $"/start {invite.PlaintextToken}", MessageId: 50)).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(2, 7001L, true, 7001L, 0, "1984-05-12")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(3, 7001L, true, 7001L, 0, CallbackQueryId: "cb-self-sex", CallbackData: "onb:sex:m")).ConfigureAwait(false);

        Assert.Empty(graph.Transport.CreatedForumTopics);
        TopicPatientRouteRecord selfRoute = (await graph.ControlRepo.ResolveActiveTopicRouteAsync(7001L, 0, CancellationToken.None).ConfigureAwait(false))!;
        Assert.Equal(TopicPurpose.Clinical, selfRoute.TopicPurpose);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(4, 7001L, true, 7001L, 0, "/dependant add")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(5, 7001L, true, 7001L, 0, "Eva Nováková")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(6, 7001L, true, 7001L, 0, "2019-08-20")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(7, 7001L, true, 7001L, 0, CallbackQueryId: "cb-eva-sex", CallbackData: "dep:sex:f")).ConfigureAwait(false);

        (long _, int evaThreadId, string evaTitle) = Assert.Single(graph.Transport.CreatedForumTopics);
        Assert.Contains("Pediatric", evaTitle, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(8, 7001L, true, 7001L, 0, "/trainer start")).ConfigureAwait(false);
        (long _, int trainerThreadId, string trainerTitle) = graph.Transport.CreatedForumTopics[1];
        Assert.Equal("🏋️ Personal Trainer — Jan Novák", trainerTitle);
        return (userId, selfRoute.PatientId, evaThreadId, trainerThreadId);
    }

    private async Task VerifyTrainerPdfRefusalAcrossLocalesAsync(
        DisposableHostGraph graph,
        VaultKeyManager keyManager,
        Guid userId,
        int selfTrainerThreadId)
    {
        ReadOnlyMemory<byte> trainerPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "en-US", "Jan Novák", new DateOnly(1984, 5, 12), null, "Synthetic Lab",
            _workspace.Clock.GetUtcNow(), [new SyntheticLabPdfRowSpec("Glucose", "5.2", "mmol/L")]));
        graph.Transport.RegisterDownloadableFile("trainer-pdf", trainerPdf);
        string blobsDir = Path.Combine(keyManager.GetUserVaultDirectoryPath(userId), "blobs");

        (string Caption, string ExpectedMarker)[] locales =
        [
            ("Please analyze this blood test", "Clinical PDF and image uploads are blocked"),
            ("Пожалуйста посмотри этот анализ крови", "Загрузка медицинских PDF и снимков в теме Персонального тренера запрещена"),
            ("Prosím zkontroluj tyto krevní výsledky", "Nahrávání lékařských PDF a snímků v tématu Osobního trenéra je zablokováno"),
        ];

        int updId = 20;
        foreach ((string caption, string expectedMarker) in locales)
        {
            await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
                updId++, 7001L, true, 7001L, selfTrainerThreadId, caption,
                new BotDocumentAttachment("trainer-pdf", "blood.pdf", "application/pdf", trainerPdf.Length))).ConfigureAwait(false);

            Assert.Empty(graph.Transport.DownloadedFileIds);
            Assert.Empty(Directory.EnumerateFiles(blobsDir, "*.enc"));
            Assert.Contains(expectedMarker, graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
            Assert.Contains("#0", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        }
    }

    private static async Task VerifyForgedForceImportRejectedAndRerouteSucceedsAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid selfPatientId,
        int evaClinicalThreadId,
        int quarantineMsgId,
        BotInlineButton[] buttons)
    {
        var janClinicalScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, selfPatientId, PatientRelationship.Self, 7001L, 0, new DateOnly(1984, 5, 12), SexAtBirth.Male, "en"), factory);
        Assert.Empty(await janClinicalScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false));

        string routeCallback = buttons.Single(b => b.CallbackData.EndsWith(":route", StringComparison.Ordinal)).CallbackData;
        string token8 = routeCallback.Split(':')[1];
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(41, 7001L, true, 7001L, 0, CallbackQueryId: "cb-forged-alias", CallbackData: $"qdoc:{token8}:alias")).ConfigureAwait(false);
        Assert.Empty(await janClinicalScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false));

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(42, 7001L, true, 7001L, 0, CallbackQueryId: "cb-route-eva", CallbackData: routeCallback, MessageId: quarantineMsgId)).ConfigureAwait(false);

        PatientProfile evaProfile = (await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false))
            .Single(p => p.Relationship == PatientRelationship.Child);
        var evaClinicalScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, evaProfile.PatientId, PatientRelationship.Child, 7001L, evaClinicalThreadId, evaProfile.DateOfBirth, evaProfile.SexAtBirth, "en"), factory);

        Assert.Empty(await janClinicalScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false));
        Assert.Equal("6768-6", Assert.Single(await evaClinicalScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false)).LoincCode?.Value);
    }

    [Fact]
    public async Task EndToEndMultilingualIngestion_ClinicalConsultation_BiomarkerPngChart_AndTrainerJourney_Verified_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("e2e-clinical-and-trainer");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        await OnboardAndIngestMultilingualCreatinineSeriesAsync(graph).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            20, 7001L, true, 7001L, 0, "Оцени динамику моего креатинина по загруженным анализам крови."), TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Contains("Информационная справка", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            21, 7001L, true, 7001L, 0, "/chart 2160-0"), TestContext.Current.CancellationToken).ConfigureAwait(true);

        SentBotPhotoRecord clinicalChart = Assert.Single(graph.Transport.SentPhotos);
        Assert.Equal(0, clinicalChart.MessageThreadId);
        TempVaultWorkspace.AssertValidInMemoryPng(clinicalChart.PngBytes, expectedWidth: 1200, expectedHeight: 720);
        Assert.Empty(Directory.EnumerateFiles(vaultDir, "*.png", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(vaultDir, "*.pdf", SearchOption.AllDirectories));

        await RunEndToEndPersonalTrainerJourneyAndChartVerificationAsync(graph, vaultDir).ConfigureAwait(true);
    }

    private async Task OnboardAndIngestMultilingualCreatinineSeriesAsync(DisposableHostGraph graph)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Jan Novák", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, 7001L, true, 7001L, 0, $"/start {invite.PlaintextToken}")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(2, 7001L, true, 7001L, 0, "1984-05-12")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(3, 7001L, true, 7001L, 0, CallbackQueryId: "cb-sex", CallbackData: "onb:sex:m")).ConfigureAwait(false);

        SyntheticClinicalPdfSpec[] specs =
        [
            new("cs-CZ", "Jan Novák", new DateOnly(1984, 5, 12), "840512/0000", "Praha Lab", now.AddDays(-90), [new SyntheticLabPdfRowSpec("Kreatinin", "84,0", "umol/L", "62 - 106")]),
            new("ru-RU", "Jan Novak", new DateOnly(1984, 5, 12), null, "Синтетическая Лаборатория", now.AddDays(-45), [new SyntheticLabPdfRowSpec("Креатинин", "92,0", "мкмоль/л", "62 - 106")]),
            new("en-US", "Jan Novak", new DateOnly(1984, 5, 12), null, "Synthetic Reference Lab", now.AddDays(-2), [new SyntheticLabPdfRowSpec("Creatinine", "1.05", "mg/dL", "0.70 - 1.20")]),
        ];

        for (int i = 0; i < specs.Length; i++)
        {
            string fileId = $"pdf-long-{i}";
            ReadOnlyMemory<byte> pdfBytes = SyntheticClinicalPdfGenerator.GeneratePdfBytes(specs[i]);
            graph.Transport.RegisterDownloadableFile(fileId, pdfBytes);
            await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
                10 + i, 7001L, true, 7001L, 0, DocumentAttachment: new BotDocumentAttachment(fileId, $"report-{i}.pdf", "application/pdf", pdfBytes.Length))).ConfigureAwait(false);
        }
    }

    private async Task RunEndToEndPersonalTrainerJourneyAndChartVerificationAsync(DisposableHostGraph graph, string vaultDir)
    {
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(30, 7001L, true, 7001L, 0, "/trainer start")).ConfigureAwait(false);
        int trainerThreadId = Assert.Single(graph.Transport.CreatedForumTopics).ThreadId;

        await CompleteInteractiveTrainerGoalWizardAsync(graph, trainerThreadId).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            40, 7001L, true, 7001L, trainerThreadId, "did 3 sets of 10 reps of romanian dead lift 80kg")).ConfigureAwait(false);

        SentBotTextRecord workoutCard = graph.Transport.SentTexts[^1];
        BotInlineButton[] wsetButtons = workoutCard.InlineKeyboard!.SelectMany(static r => r).ToArray();
        string editCb = wsetButtons.Single(b => b.CallbackData.EndsWith(":edit", StringComparison.Ordinal)).CallbackData;
        string painCb = wsetButtons.Single(b => b.CallbackData.EndsWith(":pain", StringComparison.Ordinal)).CallbackData;

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(41, 7001L, true, 7001L, trainerThreadId, CallbackQueryId: "cb-edit", CallbackData: editCb, MessageId: workoutCard.MessageId)).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(42, 7001L, true, 7001L, trainerThreadId, "10 85")).ConfigureAwait(false);
        Assert.Contains(graph.Transport.EditedTexts, m => m.Text.Contains("85.0 kg", StringComparison.Ordinal) && m.Text.Contains("2450.0 kg", StringComparison.Ordinal));

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(43, 7001L, true, 7001L, trainerThreadId, CallbackQueryId: "cb-pain", CallbackData: painCb, MessageId: workoutCard.MessageId)).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(44, 7001L, true, 7001L, trainerThreadId, "lower_back | 4 | mild tightness on last rep")).ConfigureAwait(false);
        Assert.Contains(graph.Transport.EditedTexts, m => m.Text.Contains("Pain Flagged: lower_back (severity 4/10)", StringComparison.Ordinal));

        _workspace.Clock.Advance(TimeSpan.FromDays(7));
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(45, 7001L, true, 7001L, trainerThreadId, "румынская тяга 3х10 по 82,5 кг")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(46, 7001L, true, 7001L, trainerThreadId, "/trainer routine")).ConfigureAwait(false);
        Assert.Contains("diary sessions reviewed", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(47, 7001L, true, 7001L, trainerThreadId, "/trainer progress romanian_deadlift")).ConfigureAwait(false);
        Assert.Equal(2, graph.Transport.SentPhotos.Count);
        SentBotPhotoRecord trainerChart = graph.Transport.SentPhotos[^1];
        Assert.Equal(trainerThreadId, trainerChart.MessageThreadId);
        TempVaultWorkspace.AssertValidInMemoryPng(trainerChart.PngBytes, expectedWidth: 1200, expectedHeight: 720);
        Assert.Empty(Directory.EnumerateFiles(vaultDir, "*.png", SearchOption.AllDirectories));
    }

    private static async Task CompleteInteractiveTrainerGoalWizardAsync(DisposableHostGraph graph, int trainerThreadId)
    {
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(31, 7001L, true, 7001L, trainerThreadId, "/trainer goal")).ConfigureAwait(false);
        int msgId = graph.Transport.SentTexts[^1].MessageId;
        string[] steps = ["tgoal:type:0", "tgoal:days:4", "tgoal:mins:60", "tgoal:eq:0", "tgoal:eqok:1", "tgoal:defsum:1"];
        for (int i = 0; i < steps.Length; i++)
        {
            await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
                32 + i, 7001L, true, 7001L, trainerThreadId, CallbackQueryId: $"g-{i}", CallbackData: steps[i], MessageId: msgId)).ConfigureAwait(false);
        }

        Assert.Contains("Training Goal Saved", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TelegramPollingBackgroundService_LiveMidTurnElicitationCallbackAndText_ResolvesUnderTwoSecondsWithoutDeadlock_Async(
        bool answerViaInlineButton)
    {
        string modeSuffix = answerViaInlineButton ? "btn" : "txt";
        string vaultDir = _workspace.CreateChildDirectory($"live-polling-elicitation-{modeSuffix}");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);

        var transport = new FakeTelegramBotTransport();
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var agentTransport = CreateClarificationRequestingAgentTransport(evidenceProvider, _workspace.Clock);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, transport, evidenceProvider, agentTransport);

        using var loggerSink = new RecordingLoggerProvider();
        using var loggerFactory = new LoggerFactory([loggerSink]);
        (BotHostStartupInitializer startupInit, IOptions<TelegramOptions> tgOptions) = CreatePollingOptionsAndInitializer(vaultDir, factory);
        await startupInit.InitializeAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        await OnboardSingleSelfPatientForPollingAsync(graph, chatId: 7101L, senderId: 7101L).ConfigureAwait(true);

        var coordinator = new LivePollingElicitationHarness(transport, chatId: 7101L, senderId: 7101L, answerViaInlineButton);
        using var worker = new TelegramPollingBackgroundService(
            graph.Transport,
            graph.Dispatcher,
            graph.ControlRepo,
            startupInit,
            tgOptions,
            _workspace.Clock,
            logger: loggerFactory.CreateLogger<TelegramPollingBackgroundService>());
        using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var stopwatch = Stopwatch.StartNew();
        await worker.StartAsync(stopCts.Token).ConfigureAwait(true);
        try
        {
            _ = await coordinator.WaitForConsultationCompletedAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken).ConfigureAwait(true);
        }
        finally
        {
            await stopCts.CancelAsync().ConfigureAwait(true);
            await worker.StopAsync(CancellationToken.None).ConfigureAwait(true);
        }

        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Live polling elicitation took {stopwatch.Elapsed.TotalMilliseconds:F0} ms (>= 2000 ms).");
        Assert.DoesNotContain(loggerSink.Entries, static e => e.Level >= LogLevel.Error);

        if (answerViaInlineButton)
        {
            Assert.Contains("cb-eli-inline", transport.AnsweredCallbackIds, StringComparer.Ordinal);
        }

        string synthesisPrompt = Assert.Single(agentTransport.CapturedRequests, static r => r.Role == AgentRoleKind.ClinicalSynthesis).ScrubbedUserPrompt;
        string expectedClarification = answerViaInlineButton
            ? "[Clarification]: More than 1 month"
            : "[Clarification]: Started 4 days ago upon standing";
        Assert.Contains(expectedClarification, synthesisPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CraftedQuarantineRouteCallback_WhenTargetDependantDobConflicts_RejectsWithZeroPromotedObservations_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("crafted-quarantine-route");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        (Guid userId, Guid selfPatientId, int evaClinicalThreadId, _) = await ProvisionHouseholdAndTrainerTopicsAsync(graph).ConfigureAwait(true);

        await VerifyCraftedRouteOnUnknownDobMismatchRejectedAsync(graph, factory, userId, selfPatientId, evaClinicalThreadId).ConfigureAwait(true);
        await VerifyRouteRejectedAfterDependantDobDivergesAsync(graph, factory, userId, selfPatientId, evaClinicalThreadId).ConfigureAwait(true);
    }

    private static ScriptedCopilotAgentTransport CreateClarificationRequestingAgentTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider) =>
        new((req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalTriageRouter)
            {
                return Task.FromResult<object>(new ClinicalTriagePlanDto(
                    RequiresClarificationBeforeAdvice: true,
                    ClarifyingQuestionLocalized: "How long have these symptoms persisted?",
                    SuggestedQuestionChoices: ["Less than 1 week", "More than 1 month"],
                    DetectedUserPremiseOrHypothesis: false,
                    UserPremiseSummary: null,
                    SelectedSpecialists: [ClinicalSpecialistKind.EndocrinologyMetabolic],
                    CanonicalEvidenceQueries: ["chronic kidney disease eGFR KDIGO guideline"]));
            }

            return ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, timeProvider, ct);
        });

    private async Task OnboardSingleSelfPatientForPollingAsync(DisposableHostGraph graph, long chatId, long senderId)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Jan Novák", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, chatId, true, senderId, 0, $"/start {invite.PlaintextToken}", MessageId: 10)).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(2, chatId, true, senderId, 0, "1984-05-12")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(3, chatId, true, senderId, 0, CallbackQueryId: "cb-poll-sex", CallbackData: "onb:sex:m")).ConfigureAwait(false);
    }

    private (BotHostStartupInitializer StartupInitializer, IOptions<TelegramOptions> TelegramOptions) CreatePollingOptionsAndInitializer(
        string vaultDir,
        SqlCipherConnectionFactory factory)
    {
        var tgOptions = Options.Create(new TelegramOptions
        {
            BotToken = TestConstants.GuardSafeTelegramBotToken,
            BotUsername = TestConstants.DefaultBotUsername,
            RequireTopicsEnabled = true,
            PollLimit = 10,
            PollTimeoutSeconds = 1,
        });
        var hostOptions = Options.Create(new AiMedHostOptions
        {
            DataRoot = vaultDir,
            InviteTtlMinutes = 30,
            CopilotTelemetryDisabled = true,
        });
        var startupInit = new BotHostStartupInitializer(factory, hostOptions, _workspace.Clock);
        return (startupInit, tgOptions);
    }

    private sealed class LivePollingElicitationHarness
    {
        private readonly long _chatId;
        private readonly long _senderId;
        private readonly bool _answerViaInlineButton;
        private readonly TaskCompletionSource<SentBotTextRecord> _elicitationSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _consultationCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LivePollingElicitationHarness(
            FakeTelegramBotTransport transport,
            long chatId,
            long senderId,
            bool answerViaInlineButton)
        {
            _chatId = chatId;
            _senderId = senderId;
            _answerViaInlineButton = answerViaInlineButton;
            transport.OnTextSent = ObserveOutboundMessage;
            transport.CustomGetUpdatesAsync = ServeNextPollBatchAsync;
        }

        [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Test synchronization barrier signalled by outbound transport callback.")]
        public Task<bool> WaitForConsultationCompletedAsync(TimeSpan timeout, CancellationToken ct) =>
            _consultationCompleted.Task.WaitAsync(timeout, ct);

        private void ObserveOutboundMessage(SentBotTextRecord sent)
        {
            if (sent.ChatId != _chatId)
            {
                return;
            }

            bool isElicitation = sent.InlineKeyboard?.SelectMany(static r => r)
                .Any(static b => b.CallbackData.StartsWith("eli:", StringComparison.Ordinal)) == true;

            if (isElicitation)
            {
                _elicitationSent.TrySetResult(sent);
                return;
            }

            if (sent.Text.Contains("Renal and metabolic laboratory markers", StringComparison.Ordinal))
            {
                _consultationCompleted.TrySetResult(true);
            }
        }

        private async Task<IReadOnlyList<BotInboundUpdate>> ServeNextPollBatchAsync(int? offset, CancellationToken ct)
        {
            switch (offset)
            {
                case null:
                    return [new BotInboundUpdate(50, _chatId, true, _senderId, 0, "Please evaluate my persistent fatigue and kidney labs")];

                case 51:
                    SentBotTextRecord firstEli = await _elicitationSent.Task.WaitAsync(ct).ConfigureAwait(false);
                    if (_answerViaInlineButton)
                    {
                        string choiceOneCallback = firstEli.InlineKeyboard!
                            .SelectMany(static r => r)
                            .Single(static b => b.CallbackData.EndsWith(":1", StringComparison.Ordinal))
                            .CallbackData;
                        return [new BotInboundUpdate(51, _chatId, true, _senderId, 0, MessageId: firstEli.MessageId, CallbackQueryId: "cb-eli-inline", CallbackData: choiceOneCallback)];
                    }

                    return [new BotInboundUpdate(51, _chatId, true, _senderId, 0, "Started 4 days ago upon standing")];

                default:
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                    return [];
            }
        }
    }

    private async Task VerifyCraftedRouteOnUnknownDobMismatchRejectedAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid selfPatientId,
        int evaClinicalThreadId)
    {
        ReadOnlyMemory<byte> unmatchedDobPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "cs-CZ", "Eva Nováková", new DateOnly(2015, 3, 10), "155310/0000", "Syntetická Laboratoř Brno",
            _workspace.Clock.GetUtcNow().AddDays(-1), [new SyntheticLabPdfRowSpec("Kreatinin", "71,0", "umol/L", "45 - 90")]));
        graph.Transport.RegisterDownloadableFile("unmatched-dob-pdf", unmatchedDobPdf);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            60, 7001L, true, 7001L, 0,
            DocumentAttachment: new BotDocumentAttachment("unmatched-dob-pdf", "unmatched_dob.pdf", "application/pdf", unmatchedDobPdf.Length))).ConfigureAwait(false);

        SentBotTextRecord quarantinePrompt = graph.Transport.SentTexts[^1];
        BotInlineButton[] buttons = quarantinePrompt.InlineKeyboard!.SelectMany(static r => r).ToArray();
        Assert.DoesNotContain(buttons, static b => b.CallbackData.EndsWith(":route", StringComparison.Ordinal));

        string discardCb = buttons.Single(static b => b.CallbackData.EndsWith(":discard", StringComparison.Ordinal)).CallbackData;
        string token8 = discardCb.Split(':')[1];

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            61, 7001L, true, 7001L, 0,
            MessageId: quarantinePrompt.MessageId,
            CallbackQueryId: "cb-crafted-route-1",
            CallbackData: $"qdoc:{token8}:route")).ConfigureAwait(false);

        await AssertZeroPromotedObservationsAcrossHouseholdAsync(graph, factory, userId, selfPatientId, evaClinicalThreadId).ConfigureAwait(false);
    }

    private async Task VerifyRouteRejectedAfterDependantDobDivergesAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid selfPatientId,
        int evaClinicalThreadId)
    {
        ReadOnlyMemory<byte> evaDobPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "cs-CZ", "Eva Nováková", new DateOnly(2019, 8, 20), "195820/0000", "Syntetická Dětská Laboratoř",
            _workspace.Clock.GetUtcNow().AddHours(-6), [new SyntheticLabPdfRowSpec("Alkalická fosfatáza", "4,65", "ukat/L", "2,37 - 5,58")]));
        graph.Transport.RegisterDownloadableFile("diverged-dob-pdf", evaDobPdf);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            70, 7001L, true, 7001L, 0,
            DocumentAttachment: new BotDocumentAttachment("diverged-dob-pdf", "eva_diverged.pdf", "application/pdf", evaDobPdf.Length))).ConfigureAwait(false);

        SentBotTextRecord prompt = graph.Transport.SentTexts[^1];
        string routeCallback = prompt.InlineKeyboard!
            .SelectMany(static r => r)
            .Single(static b => b.CallbackData.EndsWith(":route", StringComparison.Ordinal))
            .CallbackData;

        PatientProfile eva = (await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false))
            .Single(static p => p.Relationship == PatientRelationship.Child);
        _ = await graph.VaultRepo.UpsertPatientProfileAsync(
            userId,
            eva with { DateOfBirth = new DateOnly(2020, 1, 15), UpdatedAtUtc = _workspace.Clock.GetUtcNow() },
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            71, 7001L, true, 7001L, 0,
            MessageId: prompt.MessageId,
            CallbackQueryId: "cb-crafted-route-2",
            CallbackData: routeCallback)).ConfigureAwait(false);

        await AssertZeroPromotedObservationsAcrossHouseholdAsync(graph, factory, userId, selfPatientId, evaClinicalThreadId).ConfigureAwait(false);
    }

    private static async Task AssertZeroPromotedObservationsAcrossHouseholdAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid selfPatientId,
        int evaClinicalThreadId)
    {
        PatientProfile eva = (await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false))
            .Single(static p => p.Relationship == PatientRelationship.Child);

        var janScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, selfPatientId, PatientRelationship.Self, 7001L, 0, new DateOnly(1984, 5, 12), SexAtBirth.Male, "en"),
            factory);
        var evaScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, eva.PatientId, PatientRelationship.Child, 7001L, evaClinicalThreadId, eva.DateOfBirth, eva.SexAtBirth, "en"),
            factory);

        Assert.Empty(await janScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false));
        Assert.Empty(await evaScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false));
        Assert.Empty(await janScope.GetClinicalDocumentsAsync(20, CancellationToken.None).ConfigureAwait(false));
        Assert.Empty(await evaScope.GetClinicalDocumentsAsync(20, CancellationToken.None).ConfigureAwait(false));
    }

    [Fact]
    public async Task PersonalTrainerDispatcher_ScrubsPatientNamesAcrossPromptsVaultAndEvidenceFirewall_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("trainer-pii-scrub-e2e");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        int blockedEvidenceChecks = 0;
        using var agentTransport = CreateNameBlocklistProbingTrainerTransport(evidenceProvider, _workspace.Clock, () => blockedEvidenceChecks++);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);

        (Guid userId, int trainerThreadId) = await ProvisionAlexAndMiaTrainerHouseholdAsync(graph).ConfigureAwait(true);
        await ExerciseTrainerGoalLogPainAndCoachingTurnsForAlexAsync(graph, trainerThreadId).ConfigureAwait(true);

        Assert.Equal(2, blockedEvidenceChecks);
        AssertCapturedTrainerRequestsScrubbedAndBlocklisted(agentTransport.CapturedRequests);
        await AssertTrainerVaultRowsScrubbedOfPatientNamesAsync(factory, userId).ConfigureAwait(true);
    }

    private static ScriptedCopilotAgentTransport CreateNameBlocklistProbingTrainerTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider,
        Action onBlockedEvidenceVerified) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.PersonalTrainerCoach)
            {
                _ = await Assert.ThrowsAsync<PhiEgressBlockedException>(() =>
                    ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<object>(
                        req,
                        "search_sports_medicine_evidence",
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["canonicalEnglishQuery"] = "Alex Novak romanian deadlift hamstring eccentric loading",
                            ["maxChunks"] = 4,
                        },
                        ct)).ConfigureAwait(false);

                _ = await Assert.ThrowsAsync<PhiEgressBlockedException>(() =>
                    ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<object>(
                        req,
                        "search_sports_medicine_evidence",
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["canonicalEnglishQuery"] = "Mia youth posterior chain conditioning guideline",
                            ["maxChunks"] = 4,
                        },
                        ct)).ConfigureAwait(false);

                object? cleanEvidence = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<object>(
                    req,
                    "search_sports_medicine_evidence",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["canonicalEnglishQuery"] = "romanian deadlift hamstring eccentric loading guideline",
                        ["maxChunks"] = 4,
                    },
                    ct).ConfigureAwait(false);
                Assert.NotNull(cleanEvidence);
                onBlockedEvidenceVerified();
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, timeProvider, ct).ConfigureAwait(false);
        });

    private async Task<(Guid UserId, int TrainerThreadId)> ProvisionAlexAndMiaTrainerHouseholdAsync(DisposableHostGraph graph)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Alex Novak", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, 7201L, true, 7201L, 0, $"/start {invite.PlaintextToken}")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(2, 7201L, true, 7201L, 0, "1988-03-14")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(3, 7201L, true, 7201L, 0, CallbackQueryId: "cb-alex-sex", CallbackData: "onb:sex:m")).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(4, 7201L, true, 7201L, 0, "/dependant add")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(5, 7201L, true, 7201L, 0, "Mia Novak")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(6, 7201L, true, 7201L, 0, "2015-09-01")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(7, 7201L, true, 7201L, 0, CallbackQueryId: "cb-mia-sex", CallbackData: "dep:sex:f")).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(8, 7201L, true, 7201L, 0, "/trainer start")).ConfigureAwait(false);
        int trainerThreadId = graph.Transport.CreatedForumTopics[^1].ThreadId;
        return (userId, trainerThreadId);
    }

    private static async Task ExerciseTrainerGoalLogPainAndCoachingTurnsForAlexAsync(
        DisposableHostGraph graph,
        int trainerThreadId)
    {
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            10, 7201L, true, 7201L, trainerThreadId,
            "/trainer goal hypertrophy 4 60 Build posterior chain strength for Alex Novak while coaching Mia Novak")).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            11, 7201L, true, 7201L, trainerThreadId,
            "Alex Novak did 3 sets of 10 reps of romanian dead lift 80kg")).ConfigureAwait(false);

        SentBotTextRecord workoutCard = graph.Transport.SentTexts[^1];
        string painCallback = workoutCard.InlineKeyboard!
            .SelectMany(static row => row)
            .Single(static button => button.CallbackData.EndsWith(":pain", StringComparison.Ordinal))
            .CallbackData;

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            12, 7201L, true, 7201L, trainerThreadId,
            MessageId: workoutCard.MessageId, CallbackQueryId: "cb-alex-pain", CallbackData: painCallback)).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            13, 7201L, true, 7201L, trainerThreadId,
            "lower_back | 4 | mild pull reported by Alex Novak")).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            14, 7201L, true, 7201L, trainerThreadId,
            "Alex Novak logged hinge work today; please build the next safe routine for Alex Novak and Mia Novak")).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            15, 7201L, true, 7201L, trainerThreadId,
            "/trainer routine Adjust next week posterior chain volume for Alex Novak")).ConfigureAwait(false);
    }

    private static void AssertCapturedTrainerRequestsScrubbedAndBlocklisted(IReadOnlyList<AgentTurnRequest> capturedRequests)
    {
        AgentTurnRequest[] coachRequests = capturedRequests
            .Where(static r => r.Role == AgentRoleKind.PersonalTrainerCoach)
            .ToArray();
        AgentTurnRequest[] verifierRequests = capturedRequests
            .Where(static r => r.Role == AgentRoleKind.PersonalTrainerSafetyVerifier)
            .ToArray();

        Assert.Equal(2, coachRequests.Length);
        Assert.Equal(2, verifierRequests.Length);

        foreach (AgentTurnRequest request in coachRequests.Concat(verifierRequests))
        {
            Assert.Contains(LlmPromptPiiScrubber.PatientToken, request.ScrubbedUserPrompt, StringComparison.Ordinal);
            Assert.DoesNotContain("Alex Novak", request.ScrubbedUserPrompt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Alex", request.ScrubbedUserPrompt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Novak", request.ScrubbedUserPrompt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Mia", request.ScrubbedUserPrompt, StringComparison.OrdinalIgnoreCase);

            Assert.NotNull(request.KnownPatientNames);
            Assert.Contains("Alex Novak", request.KnownPatientNames, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Alex", request.KnownPatientNames, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Novak", request.KnownPatientNames, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Mia Novak", request.KnownPatientNames, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Mia", request.KnownPatientNames, StringComparer.OrdinalIgnoreCase);
        }
    }

    private static async Task AssertTrainerVaultRowsScrubbedOfPatientNamesAsync(
        SqlCipherConnectionFactory factory,
        Guid userId)
    {
        SqliteConnection conn = await factory.OpenMedicalVaultConnectionAsync(userId, CancellationToken.None).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            string goalSummary;
            using (SqliteCommand goalCmd = conn.CreateCommand())
            {
                goalCmd.CommandText = "SELECT target_summary FROM training_goals LIMIT 1;";
                goalSummary = Assert.IsType<string>(await goalCmd.ExecuteScalarAsync().ConfigureAwait(false));
            }

            string rawFeedback;
            using (SqliteCommand feedbackCmd = conn.CreateCommand())
            {
                feedbackCmd.CommandText = "SELECT raw_user_feedback FROM workout_sessions LIMIT 1;";
                rawFeedback = Assert.IsType<string>(await feedbackCmd.ExecuteScalarAsync().ConfigureAwait(false));
            }

            string painNotes;
            using (SqliteCommand painCmd = conn.CreateCommand())
            {
                painCmd.CommandText = "SELECT pain_notes FROM workout_sets WHERE pain_flag = 1 LIMIT 1;";
                painNotes = Assert.IsType<string>(await painCmd.ExecuteScalarAsync().ConfigureAwait(false));
            }

            foreach (string persistedText in new[] { goalSummary, rawFeedback, painNotes })
            {
                Assert.Contains(LlmPromptPiiScrubber.PatientToken, persistedText, StringComparison.Ordinal);
                Assert.DoesNotContain("Alex", persistedText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Novak", persistedText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Mia", persistedText, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
