using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

[Collection("NonParallelPollingTiming")]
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
    public async Task SingleChatOnboarding_CreatesZeroForumTopics_WorksWithHasTopicsEnabledFalse_AndLegacyThreadIdsNeverFail_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("single-chat-onboarding");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        var transport = new FakeTelegramBotTransport { HasTopicsEnabled = false };
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, transport: transport);

        // 1. Verify TelegramPollingBackgroundService starts cleanly with HasTopicsEnabled == false.
        (BotHostStartupInitializer startupInit, IOptions<TelegramOptions> tgOptions) = CreatePollingOptionsAndInitializer(vaultDir, factory);
        using var worker = new TelegramPollingBackgroundService(
            transport, graph.Dispatcher, graph.ControlRepo, startupInit, tgOptions, _workspace.Clock);
        TaskCompletionSource<bool> polled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.CustomGetUpdatesAsync = async (_, token) =>
        {
            polled.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
            return [];
        };
        await worker.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        _ = await polled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken).ConfigureAwait(true);
        await worker.StopAsync(CancellationToken.None).ConfigureAwait(true);
        Assert.NotEmpty(transport.DeletedCommandMenus);

        // 2. Verify /start <invite> creates ZERO Forum Topics and sends a concise welcome message in thread 0.
        (Guid userId, Guid selfPatientId, Guid evaPatientId) = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);
        Assert.Empty(graph.Transport.CreatedForumTopics);

        // 3. Verify messages in thread 0 AND legacy positive thread ID #999 both succeed and NEVER report unmapped topic errors.
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(20, 7001L, true, 7001L, 0, "Please summarize kidney function assessment principles."),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Contains("Informational notice (non-SaMD)", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(21, 7001L, true, 7001L, 999, "Check my lab interpretation on a legacy thread."),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.DoesNotContain("not bound to any patient profile", graph.Transport.SentTexts[^1].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Informational notice (non-SaMD)", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);

        // 4. Verify switching between household profiles works via /patients and pat:sel:<id> in the same single chat.
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(22, 7001L, true, 7001L, 0, "/patients"), TestContext.Current.CancellationToken).ConfigureAwait(true);
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(23, 7001L, true, 7001L, 0, CallbackQueryId: "cb-sel-eva", CallbackData: $"pat:sel:{UuidV7.FormatCanonical(evaPatientId)}"),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Contains("Eva Nováková", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(24, 7001L, true, 7001L, 0, CallbackQueryId: "cb-sel-self", CallbackData: $"pat:sel:{UuidV7.FormatCanonical(selfPatientId)}"),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Contains("Jan Novák", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        Assert.Empty(graph.Transport.CreatedForumTopics);
        Assert.NotEqual(Guid.Empty, userId);

        EmojiToneGuard.AssertAllTransportOutputsEmojiFree(graph.Transport);
    }

    [Fact]
    public void TopicPatientRouteRecord_ValidateThreadAssignment_AllowsSinglePrivateChatForSelfAndDependants()
    {
        TopicPatientRouteRecord.ValidateThreadAssignment(0, TopicPurpose.Clinical, PatientRelationship.Self);
        TopicPatientRouteRecord.ValidateThreadAssignment(101, TopicPurpose.Clinical, PatientRelationship.Self);
        TopicPatientRouteRecord.ValidateThreadAssignment(0, TopicPurpose.Clinical, PatientRelationship.Child);
        TopicPatientRouteRecord.ValidateThreadAssignment(0, TopicPurpose.Clinical, PatientRelationship.Dependant);
        TopicPatientRouteRecord.ValidateThreadAssignment(103, TopicPurpose.Clinical, PatientRelationship.Child);

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => TopicPatientRouteRecord.ValidateThreadAssignment(-1, TopicPurpose.Clinical, PatientRelationship.Self));
    }

    [Fact]
    public async Task HardDobMismatchBlock_QuarantinesConflictingCzechPdf_ForbidsImportAnyway_AndReroutesToChild_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("hard-dob-block");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        (Guid userId, Guid selfPatientId, _) = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);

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

        await VerifyForgedForceImportRejectedAndRerouteSucceedsAsync(graph, factory, userId, selfPatientId, quarantinePrompt.MessageId, buttons).ConfigureAwait(true);
        Assert.Empty(graph.Transport.CreatedForumTopics);
    }

    private async Task<(Guid UserId, Guid SelfPatientId, Guid EvaPatientId)> ProvisionSingleChatHouseholdAsync(
        DisposableHostGraph graph)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Jan Novák", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, 7001L, true, 7001L, 0, $"/start {invite.PlaintextToken}", MessageId: 50)).ConfigureAwait(false);
        Assert.Empty(graph.Transport.CreatedForumTopics);

        PatientProfile selfProfile = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false));
        _ = await graph.VaultRepo.ConfirmPatientDemographicsFromDocumentAsync(userId, selfProfile.PatientId, new DateOnly(1984, 5, 12), "Jan Novák", now, CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(4, 7001L, true, 7001L, 0, "/dependant add")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(5, 7001L, true, 7001L, 0, "Eva Nováková")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(6, 7001L, true, 7001L, 0, "2019-08-20")).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(7, 7001L, true, 7001L, 0, CallbackQueryId: "cb-eva-sex", CallbackData: "dep:sex:f")).ConfigureAwait(false);

        IReadOnlyList<PatientProfile> household = await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false);
        Guid evaPatientId = household.Single(static p => p.Relationship == PatientRelationship.Child).PatientId;

        // Switch active single-chat patient back to Self (Jan Novák).
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(8, 7001L, true, 7001L, 0, CallbackQueryId: "cb-back-self", CallbackData: $"pat:sel:{UuidV7.FormatCanonical(selfProfile.PatientId)}")).ConfigureAwait(false);
        Assert.Empty(graph.Transport.CreatedForumTopics);
        return (userId, selfProfile.PatientId, evaPatientId);
    }

    private static async Task VerifyForgedForceImportRejectedAndRerouteSucceedsAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid selfPatientId,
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
            new PatientExecutionScope(userId, evaProfile.PatientId, PatientRelationship.Child, 7001L, 0, evaProfile.DateOfBirth, evaProfile.SexAtBirth, "en"), factory);

        Assert.Empty(await janClinicalScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false));
        Assert.Equal("6768-6", Assert.Single(await evaClinicalScope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false)).LoincCode?.Value);
    }

    [Fact]
    public async Task EndToEndMultilingualIngestion_ClinicalConsultation_AndBiomarkerPngChart_Verified_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("e2e-clinical-chart");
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
        Assert.Empty(graph.Transport.CreatedForumTopics);
        EmojiToneGuard.AssertAllTransportOutputsEmojiFree(graph.Transport);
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

        var transport = new FakeTelegramBotTransport { HasTopicsEnabled = false };
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        string? capturedClarificationAnswer = null;
        using var agentTransport = CreateClarificationRequestingAgentTransport(
            evidenceProvider, _workspace.Clock, ans => capturedClarificationAnswer = ans);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, transport, evidenceProvider, agentTransport);

        using var loggerSink = new RecordingLoggerProvider();
        using var loggerFactory = new LoggerFactory([loggerSink]);
        (BotHostStartupInitializer startupInit, IOptions<TelegramOptions> tgOptions) = CreatePollingOptionsAndInitializer(vaultDir, factory);
        await startupInit.InitializeAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        int selfClinicalThreadId = await OnboardSingleSelfPatientForPollingAsync(graph, chatId: 7101L, senderId: 7101L).ConfigureAwait(true);

        var coordinator = new LivePollingElicitationHarness(transport, chatId: 7101L, senderId: 7101L, selfClinicalThreadId, answerViaInlineButton);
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

        string expectedClarification = answerViaInlineButton
            ? "More than 1 month"
            : "Started 4 days ago upon standing";
        Assert.Equal(expectedClarification, capturedClarificationAnswer);
    }

    [Fact]
    public async Task CraftedQuarantineRouteCallback_WhenTargetDependantDobConflicts_RejectsWithZeroPromotedObservations_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("crafted-quarantine-route");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        (Guid userId, Guid selfPatientId, _) = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);

        await VerifyCraftedRouteOnUnknownDobMismatchRejectedAsync(graph, factory, userId, selfPatientId, 0, 0).ConfigureAwait(true);
        await VerifyRouteRejectedAfterDependantDobDivergesAsync(graph, factory, userId, selfPatientId, 0, 0).ConfigureAwait(true);
    }

    private static ScriptedCopilotAgentTransport CreateClarificationRequestingAgentTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider,
        Action<string?> onAnswerCaptured) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalConsultation && req.ElicitationBridge is not null)
            {
                ElicitationResponseDto? reply = await req.ElicitationBridge.RequestClarificationAsync(
                    new ElicitationPromptDto(
                        "How long have these symptoms persisted?",
                        ["Less than 1 week", "More than 1 month"],
                        AllowFreeform: true,
                        TargetLocale: "en"),
                    ct).ConfigureAwait(false);
                onAnswerCaptured(reply?.AnswerText);
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, timeProvider, ct).ConfigureAwait(false);
        });

    private async Task<int> OnboardSingleSelfPatientForPollingAsync(DisposableHostGraph graph, long chatId, long senderId)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Jan Novák", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, chatId, true, senderId, 0, $"/start {invite.PlaintextToken}", MessageId: 10)).ConfigureAwait(false);
        return 0;
    }

    private (BotHostStartupInitializer StartupInitializer, IOptions<TelegramOptions> TelegramOptions) CreatePollingOptionsAndInitializer(
        string vaultDir,
        SqlCipherConnectionFactory factory)
    {
        var tgOptions = Options.Create(new TelegramOptions
        {
            BotToken = TestConstants.GuardSafeTelegramBotToken,
            BotUsername = TestConstants.DefaultBotUsername,
            RequireTopicsEnabled = false,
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
        private readonly int _clinicalThreadId;
        private readonly bool _answerViaInlineButton;
        private readonly TaskCompletionSource<SentBotTextRecord> _elicitationSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _consultationCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LivePollingElicitationHarness(
            FakeTelegramBotTransport transport,
            long chatId,
            long senderId,
            int clinicalThreadId,
            bool answerViaInlineButton)
        {
            _chatId = chatId;
            _senderId = senderId;
            _clinicalThreadId = clinicalThreadId;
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
                    return [new BotInboundUpdate(50, _chatId, true, _senderId, _clinicalThreadId, "Please evaluate my persistent fatigue and kidney labs")];

                case 51:
                    SentBotTextRecord firstEli = await _elicitationSent.Task.WaitAsync(ct).ConfigureAwait(false);
                    if (_answerViaInlineButton)
                    {
                        string choiceOneCallback = firstEli.InlineKeyboard!
                            .SelectMany(static r => r)
                            .Single(static b => b.CallbackData.EndsWith(":1", StringComparison.Ordinal))
                            .CallbackData;
                        return [new BotInboundUpdate(51, _chatId, true, _senderId, _clinicalThreadId, MessageId: firstEli.MessageId, CallbackQueryId: "cb-eli-inline", CallbackData: choiceOneCallback)];
                    }

                    return [new BotInboundUpdate(51, _chatId, true, _senderId, _clinicalThreadId, "Started 4 days ago upon standing")];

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
        int selfClinicalThreadId,
        int evaClinicalThreadId)
    {
        ReadOnlyMemory<byte> unmatchedDobPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "cs-CZ", "Eva Nováková", new DateOnly(2015, 3, 10), "155310/0000", "Syntetická Laboratoř Brno",
            _workspace.Clock.GetUtcNow().AddDays(-1), [new SyntheticLabPdfRowSpec("Kreatinin", "71,0", "umol/L", "45 - 90")]));
        graph.Transport.RegisterDownloadableFile("unmatched-dob-pdf", unmatchedDobPdf);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            60, 7001L, true, 7001L, selfClinicalThreadId,
            DocumentAttachment: new BotDocumentAttachment("unmatched-dob-pdf", "unmatched_dob.pdf", "application/pdf", unmatchedDobPdf.Length))).ConfigureAwait(false);

        SentBotTextRecord quarantinePrompt = graph.Transport.SentTexts[^1];
        BotInlineButton[] buttons = quarantinePrompt.InlineKeyboard!.SelectMany(static r => r).ToArray();
        Assert.DoesNotContain(buttons, static b => b.CallbackData.EndsWith(":route", StringComparison.Ordinal));

        string discardCb = buttons.Single(static b => b.CallbackData.EndsWith(":discard", StringComparison.Ordinal)).CallbackData;
        string token8 = discardCb.Split(':')[1];

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            61, 7001L, true, 7001L, selfClinicalThreadId,
            MessageId: quarantinePrompt.MessageId,
            CallbackQueryId: "cb-crafted-route-1",
            CallbackData: $"qdoc:{token8}:route")).ConfigureAwait(false);

        await AssertZeroPromotedObservationsAcrossHouseholdAsync(graph, factory, userId, selfPatientId, selfClinicalThreadId, evaClinicalThreadId).ConfigureAwait(false);
    }

    private async Task VerifyRouteRejectedAfterDependantDobDivergesAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid selfPatientId,
        int selfClinicalThreadId,
        int evaClinicalThreadId)
    {
        ReadOnlyMemory<byte> evaDobPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "cs-CZ", "Eva Nováková", new DateOnly(2019, 8, 20), "195820/0000", "Syntetická Dětská Laboratoř",
            _workspace.Clock.GetUtcNow().AddHours(-6), [new SyntheticLabPdfRowSpec("Alkalická fosfatáza", "4,65", "ukat/L", "2,37 - 5,58")]));
        graph.Transport.RegisterDownloadableFile("diverged-dob-pdf", evaDobPdf);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            70, 7001L, true, 7001L, selfClinicalThreadId,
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
            71, 7001L, true, 7001L, selfClinicalThreadId,
            MessageId: prompt.MessageId,
            CallbackQueryId: "cb-crafted-route-2",
            CallbackData: routeCallback)).ConfigureAwait(false);

        await AssertZeroPromotedObservationsAcrossHouseholdAsync(graph, factory, userId, selfPatientId, selfClinicalThreadId, evaClinicalThreadId).ConfigureAwait(false);
    }

    private static async Task AssertZeroPromotedObservationsAcrossHouseholdAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        Guid selfPatientId,
        int selfClinicalThreadId,
        int evaClinicalThreadId)
    {
        PatientProfile eva = (await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false))
            .Single(static p => p.Relationship == PatientRelationship.Child);

        var janScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, selfPatientId, PatientRelationship.Self, 7001L, selfClinicalThreadId, new DateOnly(1984, 5, 12), SexAtBirth.Male, "en"),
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
    public async Task InstantSingleChatActivation_StuckPendingOnboardingRecovery_ConversationalDemographics_AndZeroWizards_Verified_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("adr012-instant-single-chat-zero-wizards");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var agentTransport = CreateConversationalDemographicsTransport(evidenceProvider, _workspace.Clock);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);

        Guid userId = await VerifyInstantStartSingleChatActivationAsync(graph).ConfigureAwait(true);
        await VerifyConversationalDemographicToolAndZeroWizardsAsync(graph, userId).ConfigureAwait(true);
        await VerifyStuckPendingOnboardingAccountAutoRecoversWithoutDroppingTurnAsync(graph).ConfigureAwait(true);

        EmojiToneGuard.AssertAllTransportOutputsEmojiFree(graph.Transport);
    }

    private async Task<Guid> VerifyInstantStartSingleChatActivationAsync(
        DisposableHostGraph graph)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Martin Svoboda", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(1, 7601L, true, 7601L, 0, $"/start {invite.PlaintextToken}", MessageId: 50)).ConfigureAwait(false);

        AccountRecord? activated = await graph.ControlRepo.GetAccountByIdAsync(userId, CancellationToken.None).ConfigureAwait(false);
        Assert.NotNull(activated);
        Assert.Equal(AccountStatus.Active, activated.Status);
        Assert.Contains((7601L, 50), graph.Transport.DeletedMessages);
        Assert.Empty(graph.Transport.CreatedForumTopics);

        PatientProfile selfProfile = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false));
        Assert.False(selfProfile.IsDemographicsConfirmed);
        Assert.All(graph.Transport.SentTexts, static msg => Assert.DoesNotContain("YYYY-MM-DD", msg.Text, StringComparison.Ordinal));
        Assert.All(graph.Transport.SentTexts, static msg => Assert.DoesNotContain("Care Team Workspace", msg.Text, StringComparison.Ordinal));

        return userId;
    }

    private static async Task VerifyConversationalDemographicToolAndZeroWizardsAsync(
        DisposableHostGraph graph,
        Guid userId)
    {
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(2, 7601L, true, 7601L, 0, "I am male, born 1985-04-12, and allergic to penicillin.")).ConfigureAwait(false);

        PatientProfile updatedSelf = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false));
        Assert.True(updatedSelf.IsDemographicsConfirmed);
        Assert.Equal(new DateOnly(1985, 4, 12), updatedSelf.DateOfBirth);
        Assert.Equal(SexAtBirth.Male, updatedSelf.SexAtBirth);
        Assert.Contains("Penicillin", updatedSelf.KnownAllergies, StringComparer.OrdinalIgnoreCase);

        int textCountBeforeCallbacks = graph.Transport.SentTexts.Count;
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(3, 7601L, true, 7601L, 0, CallbackQueryId: "cb-legacy-onb", CallbackData: "onb:sex:m")).ConfigureAwait(false);
        Assert.Equal(textCountBeforeCallbacks, graph.Transport.SentTexts.Count);
        Assert.Contains("cb-legacy-onb", graph.Transport.AnsweredCallbackIds, StringComparer.Ordinal);
    }

    private async Task VerifyStuckPendingOnboardingAccountAutoRecoversWithoutDroppingTurnAsync(DisposableHostGraph graph)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid stuckUserId = UuidV7.NewUuidV7(now.AddMinutes(5));
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(stuckUserId, UuidV7.NewUuidV7(now.AddMinutes(5)), "Klara Dvorakova", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now.AddMinutes(5)),
            CancellationToken.None).ConfigureAwait(false);
        _ = await graph.ControlRepo.RedeemInviteAtomicallyAsync(
            invite.TokenSha256, UuidV7.NewUuidV7(now.AddMinutes(6)), 7602L, 7602L, now.AddMinutes(6), CancellationToken.None).ConfigureAwait(false);

        AccountRecord? beforeTurn = await graph.ControlRepo.GetAccountByIdAsync(stuckUserId, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(AccountStatus.PendingOnboarding, beforeTurn?.Status);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(10, 7602L, true, 7602L, 0, "What laboratory markers assess thyroid function?")).ConfigureAwait(false);

        AccountRecord? afterTurn = await graph.ControlRepo.GetAccountByIdAsync(stuckUserId, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(AccountStatus.Active, afterTurn?.Status);
        Assert.Empty(graph.Transport.CreatedForumTopics);

        SentBotTextRecord klaraReply = graph.Transport.SentTexts.Last(static m => m.ChatId == 7602L && m.MessageThreadId == 0);
        Assert.Contains("Informational notice (non-SaMD)", klaraReply.Text, StringComparison.Ordinal);
    }

    private static readonly string[] _penicillinAllergyList = ["Penicillin"];

    private static ScriptedCopilotAgentTransport CreateConversationalDemographicsTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalConsultation
                && req.ScrubbedUserPrompt.Contains("1985-04-12", StringComparison.Ordinal))
            {
                _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<object>(
                    req,
                    "update_patient_demographics",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["dateOfBirthIso"] = "1985-04-12",
                        ["approximateAgeYears"] = null,
                        ["sexAtBirth"] = "male",
                        ["knownAllergies"] = _penicillinAllergyList,
                        ["chronicConditions"] = Array.Empty<string>(),
                    },
                    ct).ConfigureAwait(false);
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, timeProvider, ct).ConfigureAwait(false);
        });

    [Fact]
    public async Task RealHospitalPdf_NestedDecodeParmsPredictor12_InlineMultiAnalyteAndNarrativeConsultation_InGeneralPhysicianAndRootZero_Verified_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("adr012-real-hospital-pdf");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var agentTransport = CreateDocumentAndLabGroundedClinicalTransport(evidenceProvider, _workspace.Clock);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);

        await VerifyHospitalPdfJourneyForChatAsync(graph, factory, 7701L, uploadInRootZero: false, decodeParmsBeforeFilter: false, uploadMessageId: 777).ConfigureAwait(true);
        await VerifyHospitalPdfJourneyForChatAsync(graph, factory, 7702L, uploadInRootZero: true, decodeParmsBeforeFilter: true, uploadMessageId: 888).ConfigureAwait(true);

        EmojiToneGuard.AssertAllTransportOutputsEmojiFree(graph.Transport);
    }

    [Fact]
    public async Task Dispatcher_PersistsActiveUserLanguageOnTextTurn_AndMirrorsSubsequentCaptionlessPdfAndPhotoUploads_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string vaultDir = _workspace.CreateChildDirectory("persisted-lang-captionless-uploads");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        (Guid userId, int clinicalThreadId) = await OnboardEnglishTelegramClientUserAsync(graph, chatId: 7901L, ct).ConfigureAwait(true);
        Assert.Equal("en", (await graph.ControlRepo.GetAccountByIdAsync(userId, ct).ConfigureAwait(true))?.PreferredLanguageTag);

        // 1. User speaks German (despite Telegram client still sending SenderLanguageCode="en") -> persists "de"
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(2, 7901L, true, 7901L, clinicalThreadId, "Hallo, bitte prüfe meine Nierenwerte", SenderLanguageCode: "en"),
            ct).ConfigureAwait(true);
        Assert.Equal("de", (await graph.ControlRepo.GetAccountByIdAsync(userId, ct).ConfigureAwait(true))?.PreferredLanguageTag);
        Assert.Contains("Informationelle Hinweise", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);

        // 2. Slash command and captionless PDF upload keep active "de" instead of reverting to SenderLanguageCode="en"
        await VerifyCaptionlessPdfUsesPersistedGermanAsync(graph, userId, clinicalThreadId, ct).ConfigureAwait(true);

        // 3. User switches to Ukrainian -> persists "uk" -> subsequent captionless photo consultation runs in "uk"
        await VerifyCaptionlessPhotoUsesPersistedUkrainianAsync(graph, factory, userId, clinicalThreadId, ct).ConfigureAwait(true);
        EmojiToneGuard.AssertAllTransportOutputsEmojiFree(graph.Transport);
    }

    private async Task<(Guid UserId, int ClinicalThreadId)> OnboardEnglishTelegramClientUserAsync(
        DisposableHostGraph graph,
        long chatId,
        CancellationToken ct)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Anna Berg", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            ct).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(1, chatId, true, chatId, 0, $"/start {invite.PlaintextToken}", SenderLanguageCode: "en", MessageId: 5),
            ct).ConfigureAwait(false);

        Assert.Empty(graph.Transport.CreatedForumTopics);
        return (userId, 0);
    }

    private async Task VerifyCaptionlessPdfUsesPersistedGermanAsync(
        DisposableHostGraph graph,
        Guid userId,
        int clinicalThreadId,
        CancellationToken ct)
    {
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(3, 7901L, true, 7901L, clinicalThreadId, "/whoami", SenderLanguageCode: "en"),
            ct).ConfigureAwait(false);
        Assert.Equal("de", (await graph.ControlRepo.GetAccountByIdAsync(userId, ct).ConfigureAwait(false))?.PreferredLanguageTag);

        ReadOnlyMemory<byte> labPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "en-US", "Anna Berg", new DateOnly(1988, 3, 14), null, "Synthetic Lab",
            _workspace.Clock.GetUtcNow(), [new SyntheticLabPdfRowSpec("Creatinine", "0.92", "mg/dL", "0.60 - 1.10")]));
        graph.Transport.RegisterDownloadableFile("captionless-de-pdf", labPdf);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(
                4,
                7901L,
                true,
                7901L,
                clinicalThreadId,
                Text: null,
                DocumentAttachment: new BotDocumentAttachment("captionless-de-pdf", "labs.pdf", "application/pdf", labPdf.Length),
                SenderLanguageCode: "en"),
            ct).ConfigureAwait(false);

        SentBotTextRecord pdfSummary = graph.Transport.SentTexts[^1];
        Assert.Contains("Klinischer Bericht gespeichert", pdfSummary.Text, StringComparison.Ordinal);
        Assert.Contains("Informationelle Hinweise", pdfSummary.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Informational notice (non-SaMD)", pdfSummary.Text, StringComparison.Ordinal);
    }

    private async Task VerifyCaptionlessPhotoUsesPersistedUkrainianAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        int clinicalThreadId,
        CancellationToken ct)
    {
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(5, 7901L, true, 7901L, clinicalThreadId, "Привіт, подивись мої аналізи нирок", SenderLanguageCode: "en"),
            ct).ConfigureAwait(false);
        Assert.Equal("uk", (await graph.ControlRepo.GetAccountByIdAsync(userId, ct).ConfigureAwait(false))?.PreferredLanguageTag);

        ReadOnlyMemory<byte> samplePng = await BuildSmallSyntheticPngAsync(ct).ConfigureAwait(false);
        graph.Transport.RegisterDownloadableFile("captionless-uk-photo", samplePng);
        int reqCountBefore = graph.AgentTransport.CapturedRequests.Count;

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(
                6,
                7901L,
                true,
                7901L,
                clinicalThreadId,
                Text: null,
                DocumentAttachment: new BotDocumentAttachment("captionless-uk-photo", "skin.png", "image/png", samplePng.Length, IsPhotoAttachment: true),
                SenderLanguageCode: "en"),
            ct).ConfigureAwait(false);

        AgentTurnRequest[] photoTurnRequests = graph.AgentTransport.CapturedRequests.Skip(reqCountBefore).ToArray();
        Assert.NotEmpty(photoTurnRequests);
        Assert.All(photoTurnRequests, static r => Assert.Equal("uk", r.TargetLocale));

        string photoReply = graph.Transport.SentTexts[^1].Text;
        Assert.Contains("Інформаційна довідка", photoReply, StringComparison.Ordinal);
        Assert.DoesNotContain("Informational notice (non-SaMD)", photoReply, StringComparison.Ordinal);

        PatientProfile self = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, false, ct).ConfigureAwait(false));
        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, self.PatientId, PatientRelationship.Self, 7901L, clinicalThreadId, self.DateOfBirth, self.SexAtBirth, "uk", self.IsDemographicsConfirmed),
            factory);
        IReadOnlyList<ClinicalDocumentRecord> docs = await scope.GetClinicalDocumentsAsync(10, ct).ConfigureAwait(false);
        Assert.Contains(docs, static d => string.Equals(d.MimeType, "image/png", StringComparison.Ordinal) && string.Equals(d.LanguageTag, "uk-UA", StringComparison.Ordinal));
    }

    private async Task<ReadOnlyMemory<byte>> BuildSmallSyntheticPngAsync(CancellationToken ct)
    {
        DateTimeOffset t0 = _workspace.Clock.GetUtcNow();
        var spec = new ClinicalBiomarkerChartSpecDto(
            new LoincCode("2160-0"),
            new UcumUnit("umol/L"),
            "Creatinine",
            "Sample",
            "Date",
            "umol/L",
            "en",
            [new ClinicalBiomarkerChartPointDto(t0, 82m, LabAbnormalityClassification.Normal, 0)],
            []);
        return await new AiMedical.Storage.Charts.InMemoryClinicalChartRenderer()
            .RenderBiomarkerChartPngAsync(spec, ct)
            .ConfigureAwait(false);
    }

    private async Task VerifyHospitalPdfJourneyForChatAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        long chatId,
        bool uploadInRootZero,
        bool decodeParmsBeforeFilter,
        int uploadMessageId)
    {
        const string narrativeConclusion =
            "Klinicke zhodnoceni: Hranicni glykemie nalacno a zvyseny glykovany hemoglobin, doporucena kontrola za 3 mesice.";
        (Guid userId, int targetThreadId, string runtimeBirthNumber) = await ProvisionPetrAndUploadHospitalPdfAsync(
            graph, chatId, uploadInRootZero, decodeParmsBeforeFilter, uploadMessageId, narrativeConclusion).ConfigureAwait(false);

        await AssertPersistedHospitalPdfObservationsAndRedactedTextAsync(
            graph, factory, userId, chatId, targetThreadId, runtimeBirthNumber, narrativeConclusion).ConfigureAwait(false);

        await VerifyBloodResultsConsultationHydratesLabsAndNarrativeAsync(
            graph, chatId, targetThreadId, runtimeBirthNumber, narrativeConclusion).ConfigureAwait(false);
    }

    private async Task<(Guid UserId, int TargetThreadId, string RuntimeBirthNumber)> ProvisionPetrAndUploadHospitalPdfAsync(
        DisposableHostGraph graph,
        long chatId,
        bool uploadInRootZero,
        bool decodeParmsBeforeFilter,
        int uploadMessageId,
        string narrativeConclusion)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now.AddSeconds(chatId % 100));
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Petr Horák", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        long baseUpdateId = chatId * 10L;
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(baseUpdateId + 1, chatId, true, chatId, 0, $"/start {invite.PlaintextToken}", MessageId: 11)).ConfigureAwait(false);

        Assert.Empty(graph.Transport.CreatedForumTopics);
        int targetThreadId = uploadInRootZero ? 0 : 123;

        string runtimeBirthNumber = SyntheticHospitalPdfBuilder.BuildRuntimeMod11CzechBirthNumber(85, 4, 12, 124);
        byte[] hospitalPdf = SyntheticHospitalPdfBuilder.BuildNestedDecodeParmsFlatePdfBytes(
            [
                $"Pacient: Petr Horák Rodné číslo: {runtimeBirthNumber}",
                "Laboratoř: Ústřední klinická biochemie Praha",
                "Datum odběru: 28.11.2026 07:30",
                "S-UREA: 5,6 mmol/l S-CREA: 101 umol/l S-CKDEPI: 1,34 ml/s/1,73m2 P-P-GLU: 6,1 mmol/l B-HbA1c: 47,0 mmol/mol",
                narrativeConclusion,
            ],
            decodeParmsBeforeFilter: decodeParmsBeforeFilter);

        string fileId = $"hosp-pdf-{chatId}";
        graph.Transport.RegisterDownloadableFile(fileId, hospitalPdf);
        int actionsBeforeUpload = graph.Transport.SentChatActions.Count(a => a == (chatId, targetThreadId));

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            baseUpdateId + 2, chatId, true, chatId, targetThreadId, MessageId: uploadMessageId,
            DocumentAttachment: new BotDocumentAttachment(fileId, "biochemie.pdf", "application/pdf", hospitalPdf.Length))).ConfigureAwait(false);

        Assert.True(graph.Transport.SentChatActions.Count(a => a == (chatId, targetThreadId)) > actionsBeforeUpload);
        Assert.DoesNotContain((chatId, uploadMessageId), graph.Transport.DeletedMessages);

        SentBotTextRecord ingestionSummary = graph.Transport.SentTexts[^1];
        Assert.DoesNotContain("qdoc:", string.Join(",", ingestionSummary.InlineKeyboard?.SelectMany(static r => r).Select(static b => b.CallbackData) ?? []), StringComparison.Ordinal);
        Assert.Contains("Normalized laboratory observations: 5", ingestionSummary.Text, StringComparison.Ordinal);
        return (userId, targetThreadId, runtimeBirthNumber);
    }

    private static async Task VerifyBloodResultsConsultationHydratesLabsAndNarrativeAsync(
        DisposableHostGraph graph,
        long chatId,
        int targetThreadId,
        string runtimeBirthNumber,
        string narrativeConclusion)
    {
        int actionsBeforeQuestion = graph.Transport.SentChatActions.Count(a => a == (chatId, targetThreadId));
        int capturedBeforeQuestion = graph.AgentTransport.CapturedRequests.Count;

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            (chatId * 10L) + 3, chatId, true, chatId, targetThreadId, "Please comment on my blood results")).ConfigureAwait(false);

        Assert.True(graph.Transport.SentChatActions.Count(a => a == (chatId, targetThreadId)) > actionsBeforeQuestion);
        AgentTurnRequest synthesisReq = graph.AgentTransport.CapturedRequests
            .Skip(capturedBeforeQuestion)
            .Single(static r => r.Role == AgentRoleKind.ClinicalConsultation);

        Assert.Contains("80.4 mL/min/{1.73_m2}", synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains("47 mmol/mol", synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains("101 umol/L", synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains("6.1 mmol/L", synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains("5.6 mmol/L", synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains("VerifiedClinicalDocuments", synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains(narrativeConclusion, synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain(runtimeBirthNumber, synthesisReq.ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Horák", synthesisReq.ScrubbedUserPrompt, StringComparison.OrdinalIgnoreCase);

        SentBotTextRecord clinicalReply = graph.Transport.SentTexts[^1];
        Assert.Contains("eGFR 80.4 mL/min/1.73m2 and HbA1c 47.0 mmol/mol", clinicalReply.Text, StringComparison.Ordinal);
        EmojiToneGuard.AssertZeroEmojis(clinicalReply.Text, "HospitalPdfClinicalConsultationReply");
    }

    private static async Task AssertPersistedHospitalPdfObservationsAndRedactedTextAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        long chatId,
        int threadId,
        string runtimeBirthNumber,
        string expectedNarrative)
    {
        PatientProfile self = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false));
        Assert.True(self.IsDemographicsConfirmed);
        Assert.Equal(new DateOnly(1985, 4, 12), self.DateOfBirth);

        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, self.PatientId, PatientRelationship.Self, chatId, threadId, self.DateOfBirth, self.SexAtBirth, "en", isDemographicsConfirmed: true),
            factory);

        IReadOnlyList<LabObservationRecord> labs = await scope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(5, labs.Count);
        Assert.Contains(labs, static o => o.NumericValueCanonical == 5.6m && string.Equals(o.CanonicalUcumUnit?.Value, "mmol/L", StringComparison.Ordinal));
        Assert.Contains(labs, static o => string.Equals(o.LoincCode?.Value, "2160-0", StringComparison.Ordinal) && o.NumericValueCanonical == 101m);
        Assert.Contains(labs, static o => o.NumericValueCanonical == 80.4m && string.Equals(o.CanonicalUcumUnit?.Value, "mL/min/{1.73_m2}", StringComparison.Ordinal));
        Assert.Contains(labs, static o => string.Equals(o.LoincCode?.Value, "2345-7", StringComparison.Ordinal) && o.NumericValueCanonical == 6.1m);
        Assert.Contains(labs, static o => string.Equals(o.LoincCode?.Value, "4548-4", StringComparison.Ordinal) && o.NumericValueCanonical == 47.0m);

        ClinicalDocumentRecord doc = Assert.Single(await scope.GetClinicalDocumentsAsync(10, CancellationToken.None).ConfigureAwait(false));
        Assert.Equal(DocumentVerificationState.Verified, doc.VerificationState);
        Assert.NotNull(doc.ExtractedRedactedText);
        Assert.Contains(expectedNarrative, doc.ExtractedRedactedText, StringComparison.Ordinal);
        Assert.Contains(DeterministicPdfExtractor.RedactedNationalIdPlaceholder, doc.ExtractedRedactedText, StringComparison.Ordinal);
        Assert.DoesNotContain(runtimeBirthNumber, doc.ExtractedRedactedText, StringComparison.Ordinal);
    }

    private static ScriptedCopilotAgentTransport CreateDocumentAndLabGroundedClinicalTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider) =>
        new(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.ClinicalConsultation)
            {
                System.Text.Json.JsonElement[] labs = (await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<System.Text.Json.JsonElement[]>(
                    req,
                    "get_lab_observations",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["loincCode"] = null, ["maxResults"] = 20 },
                    ct).ConfigureAwait(false)) ?? [];

                System.Text.Json.JsonElement[] docs = (await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<System.Text.Json.JsonElement[]>(
                    req,
                    "get_clinical_document_excerpts",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxResults"] = 5 },
                    ct).ConfigureAwait(false)) ?? [];

                string[] docProvIds = docs
                    .Select(static d => d.GetProperty("documentProvenanceId").GetString()!)
                    .ToArray();
                Guid[] obsIds = labs
                    .Select(static l => Guid.ParseExact(l.GetProperty("observationId").GetString()!, "D"))
                    .ToArray();
                EvidenceChunk chunk = evidenceProvider.ConfiguredChunks[0];

                return new GroundedClinicalAdviceDto(
                    DetectedLocale: "en",
                    EmergencyEscalationTriggered: false,
                    EmergencyEscalationBanner: null,
                    Claims:
                    [
                        new ClinicalClaimDto(
                            ClaimId: UuidV7.NewUuidV7(),
                            Section: ClinicalAdviceSection.Labs,
                            Kind: ClinicalClaimKind.PatientObservation,
                            Statement: "Your biochemistry panel shows urea 5.6 mmol/L, creatinine 101 umol/L, eGFR 80.4 mL/min/1.73m2 and HbA1c 47.0 mmol/mol with fasting glucose 6.1 mmol/L; repeat HbA1c in 3 months as noted in the report.",
                            LabObservationIds: obsIds,
                            CalculationProvenanceIds: docProvIds,
                            EvidenceChunkIds: [chunk.ChunkId],
                            Citations: [new EvidenceCitationDto(chunk.SourceId, chunk.ChunkId, chunk.Tier, chunk.CanonicalExternalId, chunk.Title)]),
                    ],
                    ClarifyingQuestions: ["Are you currently taking any glucose-lowering medications or supplements?"],
                    DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer("en", isPediatric: false));
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, timeProvider, ct).ConfigureAwait(false);
        });

    [Fact]
    public async Task AuthorizedTurnRuntimeOrAuthFailure_NeverLeavesUserInSilence_SendsLocalizedErrorReply_AndRedactsConsoleLogs_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("adr012-non-silent-redacted-failure");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        const string syntheticGitHubSecret = "TEST_REDACTED_COPILOT_PAT_SECRET_VALUE";
        const string syntheticMasterSecret = "TEST_REDACTED_MASTER_KEY_SECRET_VALUE==";

        (BotSecretRedactor redactor, RecordingLoggerProvider rawSink, ServiceProvider loggingProvider) =
            CreateRedactedDispatcherLoggerPipeline(syntheticMasterSecret, syntheticGitHubSecret);
        using (rawSink)
        using (loggingProvider)
        {
            ILogger<BotUpdateDispatcher> redactedLogger = loggingProvider.GetRequiredService<ILogger<BotUpdateDispatcher>>();
            using var throwingAgentTransport = new ScriptedCopilotAgentTransport((_, _) =>
                throw new InvalidOperationException(
                    $"Copilot runtime authentication failed: token={syntheticGitHubSecret} bot={TestConstants.GuardSafeTelegramBotToken} " +
                    $"AIMED__MASTERKEYBASE64={syntheticMasterSecret} Authorization: Bearer {TestConstants.RedactedApiKeyPlaceholder}"));

            using var graph = new DisposableHostGraph(
                keyManager, factory, _workspace.Clock, agentTransport: throwingAgentTransport, secretRedactor: redactor, logger: redactedLogger);

            await ExerciseFailingTurnsAcrossLocalesAndAssertRedactedLogsAsync(
                graph, rawSink, syntheticGitHubSecret, syntheticMasterSecret).ConfigureAwait(true);
            EmojiToneGuard.AssertAllTransportOutputsEmojiFree(graph.Transport);
        }
    }

    private static (BotSecretRedactor Redactor, RecordingLoggerProvider RawSink, ServiceProvider Provider) CreateRedactedDispatcherLoggerPipeline(
        string syntheticMasterSecret,
        string syntheticGitHubSecret)
    {
        var tgOptions = new TelegramOptions
        {
            BotToken = TestConstants.GuardSafeTelegramBotToken,
            BotUsername = TestConstants.DefaultBotUsername,
        };
        var infOptions = new LlmInferenceOptions
        {
            ApiKey = TestConstants.RedactedApiKeyPlaceholder,
            VerifierApiKey = TestConstants.RedactedVerifierKeyPlaceholder,
        };
        var redactor = new BotSecretRedactor(tgOptions, infOptions, [syntheticMasterSecret, syntheticGitHubSecret]);
        var rawSink = new RecordingLoggerProvider();
        var loggingServices = new ServiceCollection();
        loggingServices.AddSingleton(redactor);
        loggingServices.AddLogging();
        loggingServices.AddSingleton<ILoggerProvider>(rawSink);
        loggingServices.UseRedactingLoggerProviders();
        return (redactor, rawSink, loggingServices.BuildServiceProvider());
    }

    private async Task ExerciseFailingTurnsAcrossLocalesAndAssertRedactedLogsAsync(
        DisposableHostGraph graph,
        RecordingLoggerProvider rawSink,
        string syntheticGitHubSecret,
        string syntheticMasterSecret)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Lucie Králová", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, 7801L, true, 7801L, 0, $"/start {invite.PlaintextToken}")).ConfigureAwait(false);

        (int ThreadId, string Prompt, string ExpectedLocale)[] failingTurns =
        [
            (0, "Please review my latest labs", "en"),
            (0, "Пожалуйста прокомментируй мои анализы крови", "ru"),
            (0, "Prosím vyhodnoť moje laboratorní výsledky", "cs"),
        ];

        for (int i = 0; i < failingTurns.Length; i++)
        {
            (int threadId, string prompt, string expectedLocale) = failingTurns[i];
            int sentBefore = graph.Transport.SentTexts.Count;
            await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(10 + i, 7801L, true, 7801L, threadId, prompt)).ConfigureAwait(false);

            Assert.Equal(sentBefore + 1, graph.Transport.SentTexts.Count);
            SentBotTextRecord errorReply = graph.Transport.SentTexts[^1];
            Assert.Equal(threadId, errorReply.MessageThreadId);
            Assert.Equal(BotLocalizedTextCatalog.TurnProcessingErrorMessage(expectedLocale), errorReply.Text);
            EmojiToneGuard.AssertZeroEmojis(errorReply.Text, $"TurnErrorReply[{expectedLocale}]");
        }

        CapturedLogEntry[] errorLogs = rawSink.Entries.Where(static e => e.Level == LogLevel.Error).ToArray();
        Assert.Equal(3, errorLogs.Length);
        foreach (CapturedLogEntry logEntry in errorLogs)
        {
            Assert.Contains(nameof(InvalidOperationException), logEntry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(syntheticGitHubSecret, logEntry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(syntheticMasterSecret, logEntry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(TestConstants.GuardSafeTelegramBotToken, logEntry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(TestConstants.RedactedApiKeyPlaceholder, logEntry.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task StreamingDraftReplies_StopCancellation_AndConciseRichMessages_Verified_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("streaming-drafts-single-chat");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        TaskCompletionSource<bool> slowTurnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var agentTransport = new ScriptedCopilotAgentTransport(async (req, ct) =>
        {
            if (req.ScrubbedUserPrompt.Contains("STOP_ME_MID_STREAM", StringComparison.Ordinal))
            {
                slowTurnStarted.TrySetResult(true);
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, _workspace.Clock, ct).ConfigureAwait(false);
        });

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Elena Novak", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(true);

        CancellationToken ct = TestContext.Current.CancellationToken;
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, 7901L, true, 7901L, 0, $"/start {invite.PlaintextToken}"), ct).ConfigureAwait(true);
        Assert.Empty(graph.Transport.CreatedForumTopics);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(4, 7901L, true, 7901L, 0, "Review my fasting glucose and HbA1c targets"), ct).ConfigureAwait(true);
        Assert.Contains(graph.Transport.SentDrafts, static d => d.MessageThreadId == 0 && d.Text.Length == 0 && d.CanStop);
        Assert.Contains(graph.Transport.SentDrafts, static d => d.MessageThreadId == 0 && d.IsRich && d.Text.Contains("Diabetologist", StringComparison.Ordinal));
        SentBotTextRecord finalRich = graph.Transport.SentRichMessages[^1];
        Assert.Equal(0, finalRich.MessageThreadId);
        Assert.Contains("<details><summary>Clinical Notice</summary>", finalRich.Text, StringComparison.Ordinal);
        EmojiToneGuard.AssertZeroEmojis(finalRich.Text, "DiabetologistRichReply");

        TaskCompletionSource<long> capturedDraftId = new(TaskCreationOptions.RunContinuationsAsynchronously);
        graph.Transport.OnDraftSent = d =>
        {
            if (d.MessageThreadId == 0 && d.Text.Length == 0)
            {
                capturedDraftId.TrySetResult(d.DraftId);
            }
        };

        Task slowTurn = graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(5, 7901L, true, 7901L, 0, "STOP_ME_MID_STREAM please analyze"), ct);

        _ = await slowTurnStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(true);
        long activeDraftId = await capturedDraftId.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(true);
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(6, 7901L, true, 7901L, 0, StoppedGeneration: new StoppedGenerationUpdatePayload(7901L, 0, activeDraftId)), ct)
            .ConfigureAwait(true);

        await slowTurn.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(true);
        Assert.Contains("Response generation stopped", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
    }
}
