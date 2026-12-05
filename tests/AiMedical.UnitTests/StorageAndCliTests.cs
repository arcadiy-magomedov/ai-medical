using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Bot.Host.Configuration;
using AiMedical.Bot.Host.Hosting;
using AiMedical.Bot.Host.Observability;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Cli;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Training;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

[Trait("Tier", "Integration")]
public sealed class StorageAndCliTests : IDisposable
{
    private readonly TempVaultWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [Trait("Tier", "Unit")]
    [InlineData("/mnt/vault/cli-override", "/srv/aimed-env", true, false, false, null, "/mnt/vault/cli-override")]
    [InlineData("   ", "/srv/aimed-env", true, false, true, null, "/srv/aimed-env")]
    [InlineData(null, null, true, false, false, null, "/var/lib/aimed")]
    [InlineData(null, null, false, true, false, @"D:\ProgramData\", @"D:\ProgramData\AiMedical")]
    [InlineData(null, null, false, true, false, null, @"C:\ProgramData\AiMedical")]
    [InlineData(null, null, true, false, true, null, "./data")]
    [InlineData(null, null, false, true, true, @"C:\ProgramData", "./data")]
    public void DataRootResolver_EnforcesThreeTierPrecedence(
        string? cliDataRoot,
        string? envDataRoot,
        bool isLinux,
        bool isWindows,
        bool isDevelopment,
        string? windowsProgramData,
        string expected)
    {
        string resolved = DataRootResolver.Resolve(
            cliDataRoot,
            envDataRoot,
            isLinux,
            isWindows,
            isDevelopment,
            windowsProgramData);

        Assert.Equal(expected, resolved);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void DataRootResolver_SimultaneousLinuxAndWindows_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            DataRootResolver.Resolve(
                cliDataRoot: null,
                envDataRoot: null,
                isLinux: true,
                isWindows: true,
                isDevelopment: false,
                windowsProgramData: null));
    }

    [Fact]
    public async Task CliAndBotHost_DataRootParity_HelpAndVersionZeroSideEffects_Async()
    {
        string cliOverrideDir = _workspace.CreateChildDirectory("cli-tier1");
        string envOverrideDir = _workspace.CreateChildDirectory("env-tier2");

        var env = _workspace.CreateCliEnvironment(includeDataRoot: false, includeBotToken: true);
        env["AIMED__DATAROOT"] = envOverrideDir;

        string cliTier1 = CliConfigurationResolver.ResolveAndValidateDataRoot(cliOverrideDir, cliDataRootExplicitlyProvided: true, env);
        string hostTier1 = Path.GetFullPath(BotHostCommandLine.ResolveEffectiveDataRoot(cliOverrideDir, env));
        Assert.Equal(cliTier1, hostTier1);
        Assert.Equal(Path.GetFullPath(cliOverrideDir), cliTier1);

        string cliTier2 = CliConfigurationResolver.ResolveAndValidateDataRoot(null, cliDataRootExplicitlyProvided: false, env);
        string hostTier2 = Path.GetFullPath(BotHostCommandLine.ResolveEffectiveDataRoot(null, env));
        Assert.Equal(cliTier2, hostTier2);
        Assert.Equal(Path.GetFullPath(envOverrideDir), cliTier2);

        string untouchedDir = Path.Combine(_workspace.DataRoot, "never-created");
        env["AIMED__DATAROOT"] = untouchedDir;

        using var cliOut = new StringWriter();
        using var cliErr = new StringWriter();
        int cliHelpCode = await CliApplication.RunAsync(["--help"], cliOut, cliErr, env, _workspace.Clock, cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        int cliVerCode = await CliApplication.RunAsync(["--version"], cliOut, cliErr, env, _workspace.Clock, cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(0, cliHelpCode);
        Assert.Equal(0, cliVerCode);
        Assert.False(Directory.Exists(untouchedDir));

        using var hostOut = new StringWriter();
        using var hostErr = new StringWriter();
        int hostHelpCode = await BotHostCommandLine.RunAsync(["--help"], hostOut, hostErr, env, timeProvider: _workspace.Clock, cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        int hostVerCode = await BotHostCommandLine.RunAsync(["--version"], hostOut, hostErr, env, timeProvider: _workspace.Clock, cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(0, hostHelpCode);
        Assert.Equal(0, hostVerCode);
        Assert.False(Directory.Exists(untouchedDir));
    }

    [Fact]
    public async Task BotHostCommandLine_StartsAndStopsCleanly_AgainstPersistentDataRoot_Async()
    {
        string hostVaultDir = _workspace.CreateChildDirectory("bot-host-startup");
        var env = _workspace.CreateCliEnvironment(includeDataRoot: false, includeBotToken: true);
        var fakeTransport = new FakeTelegramBotTransport();
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var agentTransport = ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidenceProvider, _workspace.Clock);

        int exitCode = await RunBotHostUntilControlDbExistsAsync(hostVaultDir, env, fakeTransport, evidenceProvider, agentTransport).ConfigureAwait(true);
        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(Path.Combine(hostVaultDir, "control.db")));
    }

    private async Task<int> RunBotHostUntilControlDbExistsAsync(
        string hostVaultDir,
        IReadOnlyDictionary<string, string?> env,
        FakeTelegramBotTransport fakeTransport,
        StaticBiomedicalEvidenceProvider evidenceProvider,
        ScriptedCopilotAgentTransport agentTransport)
    {
        using var cts = new CancellationTokenSource();
        Task<int> runTask = BotHostCommandLine.RunAsync(
            ["--data-root", hostVaultDir],
            output: null,
            error: null,
            environmentOverride: env,
            configureOverrides: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ITelegramBotTransport>(fakeTransport));
                services.Replace(ServiceDescriptor.Singleton<IBiomedicalEvidenceProvider>(evidenceProvider));
                services.Replace(ServiceDescriptor.Singleton<AiMedical.Harness.Abstractions.ICopilotAgentTransport>(agentTransport));
            },
            timeProvider: _workspace.Clock,
            cancellationToken: cts.Token);

        try
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!File.Exists(Path.Combine(hostVaultDir, "control.db")) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25).ConfigureAwait(false);
            }
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        int code = await runTask.ConfigureAwait(false);
        return code;
    }

    [Fact]
    public async Task SimulatedOsReinstall_VaultReattachment_PreservesUsersRoutesBlobsAndDiaries_Async()
    {
        string persistentVault = _workspace.CreateChildDirectory("persistent-reinstall-mount");
        var env = _workspace.CreateCliEnvironment(includeDataRoot: false, includeBotToken: false);

        (Guid userId, string inviteToken) = await CreateUserViaCliJsonAsync(persistentVault, "Jan Novák", ttlMinutes: 30, env).ConfigureAwait(true);
        ReinstallSnapshot snapshot = await PopulateHostAVaultBeforeReinstallAsync(persistentVault, userId, inviteToken).ConfigureAwait(true);
        SqliteConnection.ClearAllPools();

        using var doctorOut = new StringWriter();
        using var doctorErr = new StringWriter();
        int doctorExit = await CliApplication.RunAsync(["--data-root", persistentVault, "--json", "doctor", "--offline"], doctorOut, doctorErr, env, _workspace.Clock, cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(0, doctorExit);

        using var listOut = new StringWriter();
        using var listErr = new StringWriter();
        int listExit = await CliApplication.RunAsync(["--data-root", persistentVault, "--json", "user", "list", "--status", "active"], listOut, listErr, env, _workspace.Clock, cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(0, listExit);
        Assert.Contains(UuidV7.FormatCanonical(userId), listOut.ToString(), StringComparison.Ordinal);

        await VerifyHostBReattachmentAsync(persistentVault, userId, snapshot).ConfigureAwait(true);
    }

    private sealed record ReinstallSnapshot(
        Guid SelfPatientId,
        int SelfClinicalThreadId,
        Guid ChildPatientId,
        int ChildClinicalThreadId,
        int TrainerThreadId,
        Guid UploadedBlobId,
        string ExpectedPdfSha256);

    private async Task<ReinstallSnapshot> PopulateHostAVaultBeforeReinstallAsync(
        string persistentVault,
        Guid userId,
        string inviteToken)
    {
        using var hostAKeys = new VaultKeyManager(persistentVault);
        var hostAFactory = new SqlCipherConnectionFactory(hostAKeys);
        await ControlPlaneSchemaMigrator.MigrateAsync(hostAFactory, _workspace.Clock, CancellationToken.None).ConfigureAwait(false);

        using var hostA = new DisposableHostGraph(hostAKeys, hostAFactory, _workspace.Clock);
        await CompleteSelfOnboardingViaDispatcherAsync(hostA.Dispatcher, 7001L, 7001L, inviteToken, "1984-05-12", "onb:sex:m", startUpdateId: 1).ConfigureAwait(false);
        await ProvisionChildAndTrainerViaDispatcherAsync(hostA.Dispatcher).ConfigureAwait(false);

        IReadOnlyList<PatientProfile> patients = await hostA.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, CancellationToken.None).ConfigureAwait(false);
        Guid selfPatientId = patients.Single(static p => p.Relationship == PatientRelationship.Self).PatientId;
        Guid childPatientId = patients.Single(static p => p.Relationship == PatientRelationship.Child).PatientId;

        IReadOnlyList<TopicPatientRouteRecord> routes = await hostA.ControlRepo.ListTopicRoutesByUserAsync(userId, CancellationToken.None).ConfigureAwait(false);
        TopicPatientRouteRecord selfClinical = routes.Single(r => r.PatientId == selfPatientId && r.TopicPurpose == TopicPurpose.Clinical);
        TopicPatientRouteRecord childClinical = routes.Single(r => r.PatientId == childPatientId && r.TopicPurpose == TopicPurpose.Clinical);
        TopicPatientRouteRecord selfTrainer = routes.Single(r => r.TopicPurpose == TopicPurpose.PersonalTrainer);
        Assert.True(selfClinical.MessageThreadId > 0);
        Assert.True(childClinical.MessageThreadId > 0);
        Assert.True(selfTrainer.MessageThreadId > 0);

        ReadOnlyMemory<byte> pdfBytes = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "cs-CZ", "Jan Novák", new DateOnly(1984, 5, 12), "840512/0000", "Syntetická Laboratoř Praha",
            _workspace.Clock.GetUtcNow().AddDays(-2), [new SyntheticLabPdfRowSpec("Kreatinin", "88,42", "umol/L", "62 - 106")]));
        string expectedSha = Convert.ToHexStringLower(SHA256.HashData(pdfBytes.Span));

        hostA.Transport.RegisterDownloadableFile("file-reinstall-pdf", pdfBytes);
        await hostA.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            15, 7001L, true, 7001L, selfClinical.MessageThreadId, DocumentAttachment: new BotDocumentAttachment("file-reinstall-pdf", "lab.pdf", "application/pdf", pdfBytes.Length))).ConfigureAwait(false);

        await hostA.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            16, 7001L, true, 7001L, selfTrainer.MessageThreadId, "did 3 sets of 10 reps of romanian dead lift 80kg")).ConfigureAwait(false);

        var scopeA = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, selfClinical.PatientId, PatientRelationship.Self, 7001L, selfClinical.MessageThreadId, new DateOnly(1984, 5, 12), SexAtBirth.Male, "en"),
            hostAFactory);
        Guid blobId = Assert.Single(await scopeA.GetClinicalDocumentsAsync(10, CancellationToken.None).ConfigureAwait(false)).BlobId;
        return new ReinstallSnapshot(selfClinical.PatientId, selfClinical.MessageThreadId, childClinical.PatientId, childClinical.MessageThreadId, selfTrainer.MessageThreadId, blobId, expectedSha);
    }

    private static async Task ProvisionChildAndTrainerViaDispatcherAsync(BotUpdateDispatcher dispatcher)
    {
        await dispatcher.DispatchUpdateAsync(new BotInboundUpdate(10, 7001L, true, 7001L, 0, "/dependant add")).ConfigureAwait(false);
        await dispatcher.DispatchUpdateAsync(new BotInboundUpdate(11, 7001L, true, 7001L, 0, "Eva Nováková")).ConfigureAwait(false);
        await dispatcher.DispatchUpdateAsync(new BotInboundUpdate(12, 7001L, true, 7001L, 0, "2019-08-20")).ConfigureAwait(false);
        await dispatcher.DispatchUpdateAsync(new BotInboundUpdate(13, 7001L, true, 7001L, 0, CallbackQueryId: "cb-dep-sex", CallbackData: "dep:sex:f")).ConfigureAwait(false);
        await dispatcher.DispatchUpdateAsync(new BotInboundUpdate(14, 7001L, true, 7001L, 0, "/trainer start")).ConfigureAwait(false);
    }

    private async Task VerifyHostBReattachmentAsync(string persistentVault, Guid userId, ReinstallSnapshot snapshot)
    {
        using var hostBKeys = new VaultKeyManager(persistentVault);
        var hostBFactory = new SqlCipherConnectionFactory(hostBKeys);
        await ControlPlaneSchemaMigrator.MigrateAsync(hostBFactory, _workspace.Clock, CancellationToken.None).ConfigureAwait(false);

        using var hostB = new DisposableHostGraph(hostBKeys, hostBFactory, _workspace.Clock);
        TopicPatientRouteRecord? reattachedSelf = await hostB.ControlRepo.ResolveActiveTopicRouteAsync(7001L, snapshot.SelfClinicalThreadId, CancellationToken.None).ConfigureAwait(false);
        TopicPatientRouteRecord? reattachedChild = await hostB.ControlRepo.ResolveActiveTopicRouteAsync(7001L, snapshot.ChildClinicalThreadId, CancellationToken.None).ConfigureAwait(false);
        TopicPatientRouteRecord? reattachedTrainer = await hostB.ControlRepo.ResolveActiveTopicRouteAsync(7001L, snapshot.TrainerThreadId, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal(snapshot.SelfPatientId, reattachedSelf?.PatientId);
        Assert.Equal(snapshot.ChildPatientId, reattachedChild?.PatientId);
        Assert.Equal(TopicPurpose.PersonalTrainer, reattachedTrainer?.TopicPurpose);

        var clinicalScopeB = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, snapshot.SelfPatientId, PatientRelationship.Self, 7001L, snapshot.SelfClinicalThreadId, new DateOnly(1984, 5, 12), SexAtBirth.Male, "en"),
            hostBFactory);
        IReadOnlyList<LabObservationRecord> labsB = await clinicalScopeB.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("2160-0", Assert.Single(labsB).LoincCode?.Value);

        Stream decrypted = await hostB.BlobStore.OpenDecryptedReadAsync(userId, snapshot.SelfPatientId, snapshot.UploadedBlobId, snapshot.ExpectedPdfSha256, CancellationToken.None).ConfigureAwait(false);
        await using (decrypted.ConfigureAwait(false))
        {
            using var ms = new MemoryStream();
            await decrypted.CopyToAsync(ms).ConfigureAwait(false);
            Assert.Equal(snapshot.ExpectedPdfSha256, Convert.ToHexStringLower(SHA256.HashData(ms.ToArray())));
        }

        var trainerScopeB = new SqliteTrainerPatientScope(
            new TrainerExecutionScope(userId, snapshot.SelfPatientId, PatientRelationship.Self, 7001L, snapshot.TrainerThreadId, new DateOnly(1984, 5, 12), SexAtBirth.Male, "en"),
            hostBFactory,
            _workspace.Clock);
        TrainingDiaryAnalysisDto diaryB = await trainerScopeB.GetTrainingDiaryAnalysisAsync(28, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(2400.00m, diaryB.Acute7DayTonnageKg);

        await hostB.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(50, 7001L, true, 7001L, snapshot.SelfClinicalThreadId, "/whoami")).ConfigureAwait(false);
        Assert.Contains(hostB.Transport.SentTexts, m => m.ChatId == 7001L && m.Text.Contains("Jan Novák", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SqlCipherMultiUserIsolation_TwoEncryptedMedicalVaults_WrongKeyFails_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("sqlcipher-isolation");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userA = UuidV7.NewUuidV7(now);
        Guid userB = UuidV7.NewUuidV7(now.AddSeconds(1));
        Guid patientA = UuidV7.NewUuidV7(now.AddSeconds(2));

        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userA, factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);
        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userB, factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        string dbPathA = keyManager.GetUserMedicalDatabasePath(userA);
        string dbPathB = keyManager.GetUserMedicalDatabasePath(userB);
        Assert.NotEqual(dbPathA, dbPathB, StringComparer.Ordinal);
        Assert.True(File.Exists(dbPathA) && File.Exists(dbPathB));

        byte[] rawHeaderA = await ReadPrefixBytesAsync(dbPathA, 16).ConfigureAwait(true);
        Assert.False(rawHeaderA.AsSpan().SequenceEqual("SQLite format 3\0"u8));

        var vaultRepo = new SqliteMedicalVaultRepository(factory);
        await vaultRepo.UpsertPatientProfileAsync(
            userA,
            new PatientProfile(patientA, PatientRelationship.Self, "Alice Synth", "Alice Synth", [], SexAtBirth.Female, new DateOnly(1990, 3, 15), null, [], [], false, now, now),
            CancellationToken.None).ConfigureAwait(true);

        Assert.Null(await vaultRepo.GetPatientByIdAsync(userB, patientA, CancellationToken.None).ConfigureAwait(true));
        ReadOnlyMemory<byte> keyA = keyManager.DeriveMedicalDatabaseKey(userA);
        await Assert.ThrowsAsync<CryptographicException>(() =>
            SqlCipherConnectionFactory.OpenEncryptedConnectionAsync(dbPathB, keyA, CancellationToken.None)).ConfigureAwait(true);
    }

    [Fact]
    public async Task AesGcmEncryptedBlobStore_ZeroPlaintextPdfHeadersOnDisk_AndPathTraversalRejected_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("blob-encryption");
        using var keyManager = new VaultKeyManager(vaultDir);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userA = UuidV7.NewUuidV7(now);
        Guid patientA = UuidV7.NewUuidV7(now.AddSeconds(1));
        Guid patientB = UuidV7.NewUuidV7(now.AddSeconds(2));
        Guid blobId = UuidV7.NewUuidV7(now.AddSeconds(3));

        ReadOnlyMemory<byte> syntheticPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "en-US", "Alice Synth", new DateOnly(1990, 3, 15), null, "Synthetic Metro Lab", now,
            [new SyntheticLabPdfRowSpec("Glucose", "5.10", "mmol/L", "3.9 - 5.6")], UseFlateCompression: false, EncodeStringsAsUtf16Hex: false));

        var blobStore = new AesGcmEncryptedBlobStore(keyManager);
        using var inputStream = new MemoryStream(syntheticPdf.ToArray(), writable: false);
        EncryptedBlobDescriptor saved = await blobStore.SaveEncryptedAsync(
            new SaveEncryptedBlobRequest(userA, patientA, blobId, null, now), inputStream, CancellationToken.None).ConfigureAwait(true);

        byte[] onDiskBytes = await File.ReadAllBytesAsync(keyManager.GetEncryptedBlobFilePath(userA, blobId), TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(onDiskBytes.AsSpan(0, 4).SequenceEqual("AIMB"u8));
        Assert.Equal(-1, Encoding.Latin1.GetString(onDiskBytes).IndexOf("%PDF-", StringComparison.Ordinal));
        Assert.Equal(-1, Encoding.Latin1.GetString(onDiskBytes).IndexOf("Alice Synth", StringComparison.Ordinal));

        await Assert.ThrowsAnyAsync<CryptographicException>(() =>
            blobStore.OpenDecryptedReadAsync(userA, patientB, blobId, saved.PlaintextSha256Hex, CancellationToken.None)).ConfigureAwait(true);

        foreach (string bad in new[] { "../../users/victim/medical.db", @"..\control.db", "/etc/passwd", UuidV7.FormatCanonical(userA).ToUpperInvariant(), Guid.NewGuid().ToString("D") })
        {
            Assert.False(UuidV7.TryParseCanonicalUuidV7(bad, out _));
        }

        Assert.Throws<ArgumentException>(() => keyManager.GetUserVaultDirectoryPath(Guid.NewGuid()));
    }

    [Fact]
    public async Task InviteTokens_FixedTimeEquals_AndExpiredTtlRejection_Enforced_Async()
    {
        GeneratedInviteToken generated = InviteTokenGenerator.Generate();
        Assert.Equal(InviteTokenGenerator.EncodedTokenLength, generated.PlaintextToken.Length);
        Assert.True(InviteTokenGenerator.VerifyTokenConstantTime(generated.PlaintextToken, generated.TokenSha256));

        char flipped = generated.PlaintextToken[0] == 'A' ? 'B' : 'A';
        string mutated = string.Concat(flipped.ToString(), generated.PlaintextToken.AsSpan(1));
        Assert.False(InviteTokenGenerator.VerifyTokenConstantTime(mutated, generated.TokenSha256));
        Assert.False(InviteTokenGenerator.VerifyTokenConstantTime("short", generated.TokenSha256));

        string vaultDir = _workspace.CreateChildDirectory("invite-ttl");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);
        var repo = new SqliteControlPlaneRepository(factory);

        DateTimeOffset t0 = _workspace.Clock.GetUtcNow();
        GeneratedInviteToken expiringToken = InviteTokenGenerator.Generate();
        await repo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(UuidV7.NewUuidV7(t0), UuidV7.NewUuidV7(t0), "Expiring User", VaultKeyManager.GenerateAccountSalt(), expiringToken.TokenSha256, 15, "en", t0),
            CancellationToken.None).ConfigureAwait(true);

        _workspace.Clock.Advance(TimeSpan.FromMinutes(15).Add(TimeSpan.FromSeconds(1)));
        InviteRedemptionResult expiredAttempt = await repo.RedeemInviteAtomicallyAsync(
            expiringToken.TokenSha256, UuidV7.NewUuidV7(_workspace.Clock), 401L, 401L, _workspace.Clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(true);
        Assert.NotEqual(InviteRedemptionStatus.Redeemed, expiredAttempt.Status);
    }

    [Fact]
    public async Task InviteTokens_ConcurrentRedemptionRace_AllowsExactlyOneWinner_AndBlocksReplay_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("invite-races");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);
        var repo = new SqliteControlPlaneRepository(factory);

        DateTimeOffset tRace = _workspace.Clock.GetUtcNow();
        GeneratedInviteToken raceToken = InviteTokenGenerator.Generate();
        Guid raceUserId = UuidV7.NewUuidV7(tRace);
        await repo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(raceUserId, UuidV7.NewUuidV7(tRace), "Race Target", VaultKeyManager.GenerateAccountSalt(), raceToken.TokenSha256, 30, "en", tRace),
            CancellationToken.None).ConfigureAwait(true);

        byte[] rawControlDb = await File.ReadAllBytesAsync(keyManager.GetControlDatabasePath(), TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(-1, Encoding.UTF8.GetString(rawControlDb).IndexOf(raceToken.PlaintextToken, StringComparison.Ordinal));

        InviteRedemptionResult[] raceResults = await RunConcurrentInviteRaceAsync(repo, raceToken.TokenSha256, tRace).ConfigureAwait(true);
        InviteRedemptionResult singleWinner = Assert.Single(raceResults, r => r.Status == InviteRedemptionStatus.Redeemed);
        Assert.Equal(raceUserId, singleWinner.Account?.UserId);

        InviteRedemptionResult replayAttempt = await repo.RedeemInviteAtomicallyAsync(
            raceToken.TokenSha256, UuidV7.NewUuidV7(tRace.AddSeconds(10)), 9999L, 9999L, tRace.AddSeconds(10), CancellationToken.None).ConfigureAwait(true);
        Assert.NotEqual(InviteRedemptionStatus.Redeemed, replayAttempt.Status);
    }

    private static async Task<InviteRedemptionResult[]> RunConcurrentInviteRaceAsync(
        SqliteControlPlaneRepository repo,
        ReadOnlyMemory<byte> tokenSha256,
        DateTimeOffset tRace)
    {
        using var startGate = new ManualResetEventSlim(false);
        Task<InviteRedemptionResult>[] contenders = Enumerable.Range(1, 8)
            .Select(idx => Task.Run(async () =>
            {
                startGate.Wait();
                long tgId = 5000L + idx;
                return await repo.RedeemInviteAtomicallyAsync(
                    tokenSha256, UuidV7.NewUuidV7(tRace.AddMilliseconds(idx)), tgId, tgId, tRace.AddSeconds(5), CancellationToken.None).ConfigureAwait(false);
            }))
            .ToArray();

        startGate.Set();
        return await Task.WhenAll(contenders).ConfigureAwait(false);
    }

    [Fact]
    public async Task ConcurrentSqlCipherWalSafety_BotDispatcherReadsWhileCliCreatesAndRevokes_ZeroBusyErrors_Async()
    {
        string walVault = _workspace.CreateChildDirectory("wal-concurrency");
        var env = _workspace.CreateCliEnvironment(includeDataRoot: false);

        (Guid activeUserId, string activeToken) = await CreateUserViaCliJsonAsync(walVault, "Active Wal User", 30, env).ConfigureAwait(true);
        (Guid revocableUserId, string revocableToken) = await CreateUserViaCliJsonAsync(walVault, "Revocable Wal User", 30, env).ConfigureAwait(true);

        using var keyManager = new VaultKeyManager(walVault);
        var factory = new SqlCipherConnectionFactory(keyManager);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);

        await CompleteSelfOnboardingViaDispatcherAsync(graph.Dispatcher, 8101L, 8101L, activeToken, "1986-02-14", "onb:sex:f", startUpdateId: 100).ConfigureAwait(true);
        await CompleteSelfOnboardingViaDispatcherAsync(graph.Dispatcher, 8202L, 8202L, revocableToken, "1991-09-09", "onb:sex:m", startUpdateId: 200).ConfigureAwait(true);

        int activeSelfThreadId = (await graph.ControlRepo.ListTopicRoutesByUserAsync(activeUserId, TestContext.Current.CancellationToken).ConfigureAwait(true))
            .Single(static r => r.TopicPurpose == TopicPurpose.Clinical).MessageThreadId;
        int revocableSelfThreadId = (await graph.ControlRepo.ListTopicRoutesByUserAsync(revocableUserId, TestContext.Current.CancellationToken).ConfigureAwait(true))
            .Single(static r => r.TopicPurpose == TopicPurpose.Clinical).MessageThreadId;

        await ExecuteConcurrentWalBotAndCliWorkloadsAsync(graph.Dispatcher, walVault, activeSelfThreadId, revocableUserId, env).ConfigureAwait(true);

        int outboundBeforeRevokedMsg = graph.Transport.TotalOutboundInteractions;
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(3000, 8202L, true, 8202L, revocableSelfThreadId, "/whoami"), TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(outboundBeforeRevokedMsg, graph.Transport.TotalOutboundInteractions);
        Assert.Equal("ok", await ReadControlDbIntegrityCheckAsync(factory).ConfigureAwait(true));
        Assert.NotEqual(Guid.Empty, activeUserId);
    }

    private async Task ExecuteConcurrentWalBotAndCliWorkloadsAsync(
        BotUpdateDispatcher dispatcher,
        string walVault,
        int activeSelfThreadId,
        Guid revocableUserId,
        IReadOnlyDictionary<string, string?> env)
    {
        Task botPollingWorkload = Task.Run(async () =>
        {
            for (int i = 0; i < 25; i++)
            {
                await dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1000 + i, 8101L, true, 8101L, activeSelfThreadId, "/whoami")).ConfigureAwait(false);
            }
        });

        Task cliAdminWorkload = Task.Run(async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                _ = await CreateUserViaCliJsonAsync(walVault, $"Concurrent Provision {i}", 30, env).ConfigureAwait(false);
            }

            using var revOut = new StringWriter();
            using var revErr = new StringWriter();
            int revokeExit = await CliApplication.RunAsync(
                ["--data-root", walVault, "--json", "user", "revoke", "--user-id", UuidV7.FormatCanonical(revocableUserId), "--reason", "device rotation"],
                revOut, revErr, env, _workspace.Clock).ConfigureAwait(false);
            Assert.Equal(0, revokeExit);
        });

        await Task.WhenAll(botPollingWorkload, cliAdminWorkload).ConfigureAwait(false);
    }

    private static async Task<string?> ReadControlDbIntegrityCheckAsync(SqlCipherConnectionFactory factory)
    {
        SqliteConnection conn = await factory.OpenControlConnectionAsync(CancellationToken.None).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            return await cmd.ExecuteScalarAsync().ConfigureAwait(false) as string;
        }
    }

    [Fact]
    public async Task CliApplication_ProvisioningCommands_VerifyExitCodes0_2_3_4_5_Async()
    {
        string cliVault = _workspace.CreateChildDirectory("cli-provisioning");
        var baseEnv = _workspace.CreateCliEnvironment(includeDataRoot: false, includeBotToken: true);
        baseEnv["AIMED__DATAROOT"] = cliVault;

        Assert.Equal(2, await RunCliCodeOnlyAsync(["user", "create", "--display-name", "Test", "--ttl-minutes", "4"], baseEnv).ConfigureAwait(true));
        Assert.Equal(2, await RunCliCodeOnlyAsync(["user", "list", "--status", "unknown_state"], baseEnv).ConfigureAwait(true));
        Assert.Equal(2, await RunCliCodeOnlyAsync(["user", "revoke", "--user-id", "not-a-uuid"], baseEnv).ConfigureAwait(true));
        Assert.Equal(2, await RunCliCodeOnlyAsync(["--data-root", "   ", "user", "list"], baseEnv).ConfigureAwait(true));

        Assert.Equal(3, await RunCliCodeOnlyAsync(["user", "list"], new Dictionary<string, string?>(baseEnv, StringComparer.OrdinalIgnoreCase) { ["COPILOT_TELEMETRY_DISABLED"] = "false" }).ConfigureAwait(true));
        Assert.Equal(3, await RunCliCodeOnlyAsync(["user", "create", "--display-name", "NoBot"], new Dictionary<string, string?>(baseEnv, StringComparer.OrdinalIgnoreCase) { ["TELEGRAM__BOTUSERNAME"] = null }).ConfigureAwait(true));
        Assert.Equal(3, await RunCliCodeOnlyAsync(["user", "list"], new Dictionary<string, string?>(baseEnv, StringComparer.OrdinalIgnoreCase) { ["AIMED__MASTERKEYBASE64"] = "not-valid-base64!!!" }).ConfigureAwait(true));

        (Guid userId, string firstToken) = await CreateUserViaCliJsonAsync(cliVault, "Matrix Patient", 30, baseEnv).ConfigureAwait(true);
        Assert.NotEmpty(firstToken);
        Assert.Equal(0, await RunCliCodeOnlyAsync(["--json", "invite", "regenerate", "--user-id", UuidV7.FormatCanonical(userId), "--ttl-minutes", "45"], baseEnv).ConfigureAwait(true));

        string unknownUuid = UuidV7.FormatCanonical(UuidV7.NewUuidV7(_workspace.Clock.GetUtcNow().AddMinutes(1)));
        Assert.Equal(4, await RunCliCodeOnlyAsync(["user", "revoke", "--user-id", unknownUuid], baseEnv).ConfigureAwait(true));
        Assert.Equal(4, await RunCliCodeOnlyAsync(["invite", "regenerate", "--user-id", unknownUuid], baseEnv).ConfigureAwait(true));

        Assert.Equal(0, await RunCliCodeOnlyAsync(["user", "revoke", "--user-id", UuidV7.FormatCanonical(userId), "--reason", "offboarded", "--purge-vault"], baseEnv).ConfigureAwait(true));
        Assert.Equal(5, await RunCliCodeOnlyAsync(["invite", "regenerate", "--user-id", UuidV7.FormatCanonical(userId)], baseEnv).ConfigureAwait(true));
    }

    [Fact]
    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Synthetic offline test endpoints.")]
    public async Task CliApplication_DoctorAcrossCopilotOpenAiAndAzureFoundry_VerifiesExitCodes0And7_AndRedaction_Async()
    {
        string cliVault = _workspace.CreateChildDirectory("cli-doctor");
        var baseEnv = _workspace.CreateCliEnvironment(includeDataRoot: false, includeBotToken: true);
        baseEnv["AIMED__DATAROOT"] = cliVault;

        using RecordingHttpMessageHandler healthyHandler = CreateHealthyDoctorHttpHandler();
        Assert.Equal(0, await RunCliDoctorAsync(baseEnv, healthyHandler, credential: null).ConfigureAwait(true));
        await VerifyUnixInitializedVaultAclFailClosedAsync(cliVault, baseEnv, healthyHandler).ConfigureAwait(true);

        var openAiEnv = new Dictionary<string, string?>(baseEnv, StringComparer.OrdinalIgnoreCase)
        {
            ["AIMED__INFERENCE__MODE"] = "openai_compatible",
            ["AIMED__INFERENCE__BASEURL"] = "https://vllm.internal.example/v1",
            ["AIMED__INFERENCE__AUTH"] = "api_key",
            ["AIMED__INFERENCE__APIKEY"] = TestConstants.RedactedApiKeyPlaceholder,
            ["AIMED__INFERENCE__WIREAPI"] = "responses",
        };
        Assert.Equal(0, await RunCliDoctorAsync(openAiEnv, healthyHandler, credential: null).ConfigureAwait(true));
        Assert.Contains(
            healthyHandler.CapturedRequests,
            r => string.Equals(r.AuthorizationParameter, TestConstants.RedactedApiKeyPlaceholder, StringComparison.Ordinal));

        var foundryEnv = new Dictionary<string, string?>(baseEnv, StringComparer.OrdinalIgnoreCase)
        {
            ["AIMED__INFERENCE__MODE"] = "azure_foundry",
            ["AIMED__INFERENCE__BASEURL"] = "https://foundry-synth.services.ai.azure.com/api/projects/clinical-proj",
            ["AIMED__INFERENCE__AUTH"] = "entra_id",
            ["AIMED__INFERENCE__AZUREAPIVERSION"] = "2025-04-01-preview",
        };
        var okCredential = FakeEntraTokenCredential.FromStaticToken("TEST_REDACTED_ENTRA_BEARER_TOKEN_PLACEHOLDER", _workspace.Clock.GetUtcNow().AddHours(1));
        Assert.Equal(0, await RunCliDoctorAsync(foundryEnv, healthyHandler, okCredential).ConfigureAwait(true));
        Assert.All(okCredential.RequestedContexts, ctx => Assert.Equal(["https://ai.azure.com/.default"], ctx.Scopes));

        await VerifyDoctorFailuresAndRedactionAsync(foundryEnv, openAiEnv, healthyHandler).ConfigureAwait(true);
    }

    private async Task VerifyUnixInitializedVaultAclFailClosedAsync(
        string cliVault,
        IReadOnlyDictionary<string, string?> baseEnv,
        RecordingHttpMessageHandler healthyHandler)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            const UnixFileMode ownerOnlyMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            const UnixFileMode permissionBitsMask =
                ownerOnlyMode |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

            Assert.Equal(ownerOnlyMode, File.GetUnixFileMode(cliVault) & permissionBitsMask);

            File.SetUnixFileMode(
                cliVault,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            using var insecureOut = new StringWriter();
            using var insecureErr = new StringWriter();
            int widenedExit = await CliApplication.RunAsync(["doctor"], insecureOut, insecureErr, baseEnv, _workspace.Clock, healthyHandler).ConfigureAwait(false);
            Assert.Equal(7, widenedExit);
            Assert.Contains("FAIL", insecureOut.ToString(), StringComparison.Ordinal);
            Assert.NotEqual(ownerOnlyMode, File.GetUnixFileMode(cliVault) & permissionBitsMask);

            File.SetUnixFileMode(cliVault, ownerOnlyMode);
            Assert.Equal(0, await RunCliDoctorAsync(baseEnv, healthyHandler, credential: null).ConfigureAwait(false));
        }
    }

    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Synthetic loopback test endpoint.")]
    private async Task VerifyDoctorFailuresAndRedactionAsync(
        Dictionary<string, string?> foundryEnv,
        Dictionary<string, string?> openAiEnv,
        RecordingHttpMessageHandler healthyHandler)
    {
        var failingCredential = FakeEntraTokenCredential.Failing($"Entra failure carrying {TestConstants.RedactedApiKeyPlaceholder}");
        var failEnv = new Dictionary<string, string?>(foundryEnv, StringComparer.OrdinalIgnoreCase)
        {
            ["AIMED__INFERENCE__APIKEY"] = TestConstants.RedactedApiKeyPlaceholder,
        };
        using var failOut = new StringWriter();
        using var failErr = new StringWriter();
        int doctorFailCode = await CliApplication.RunAsync(["doctor"], failOut, failErr, failEnv, _workspace.Clock, healthyHandler, failingCredential).ConfigureAwait(false);
        Assert.Equal(7, doctorFailCode);
        Assert.DoesNotContain(TestConstants.RedactedApiKeyPlaceholder, failOut.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestConstants.RedactedApiKeyPlaceholder, failErr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestConstants.GuardSafeTelegramBotToken, failOut.ToString(), StringComparison.Ordinal);

        var unoptedLoopbackEnv = new Dictionary<string, string?>(openAiEnv, StringComparer.OrdinalIgnoreCase)
        {
            ["AIMED__INFERENCE__BASEURL"] = "http://localhost:11434/v1",
            ["AIMED__INFERENCE__ALLOWLOOPBACKHTTP"] = "false",
        };
        Assert.Equal(7, await RunCliDoctorAsync(unoptedLoopbackEnv, healthyHandler, credential: null).ConfigureAwait(false));
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void LinuxReleaseScriptsAndWorkflow_EnforceLfEndings_PublishSingleFileFalse_ChecksumsAndSymlinkPaths()
    {
        string repoRoot = TempVaultWorkspace.FindRepoRoot();
        string installerPath = Path.Combine(repoRoot, "deploy", "linux", "install-or-update.sh");
        string launcherPath = Path.Combine(repoRoot, "deploy", "linux", "aimed-launcher.sh");
        string releaseWorkflowPath = Path.Combine(repoRoot, ".github", "workflows", "release.yml");

        Assert.True(File.Exists(installerPath));
        Assert.True(File.Exists(launcherPath));
        Assert.True(File.Exists(releaseWorkflowPath));

        string installerText = Encoding.UTF8.GetString(File.ReadAllBytes(installerPath));
        string launcherText = Encoding.UTF8.GetString(File.ReadAllBytes(launcherPath));
        string workflowText = File.ReadAllText(releaseWorkflowPath);

        // OPS-REL-01..03: Strict LF line endings on bash scripts (zero CRLF)
        Assert.DoesNotContain("\r\n", installerText, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n", launcherText, StringComparison.Ordinal);
        Assert.StartsWith("#!/usr/bin/env bash\n", installerText, StringComparison.Ordinal);
        Assert.StartsWith("#!/usr/bin/env bash\n", launcherText, StringComparison.Ordinal);
        Assert.Contains("set -euo pipefail", installerText, StringComparison.Ordinal);
        Assert.Contains("set -euo pipefail", launcherText, StringComparison.Ordinal);

        // PublishSingleFile=false preserves copilot-runtime, runtime.node, and libe_sqlcipher.so sidecars
        Assert.Contains("-p:PublishSingleFile=false", workflowText, StringComparison.Ordinal);
        Assert.Contains("--self-contained true", workflowText, StringComparison.Ordinal);
        Assert.Contains("linux-x64", workflowText, StringComparison.Ordinal);
        Assert.Contains("linux-arm64", workflowText, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", workflowText, StringComparison.Ordinal);
        Assert.Contains("sha256sum --check SHA256SUMS.txt", workflowText, StringComparison.Ordinal);

        // Path, service user, retention, and rollback consistency across launcher & installer
        Assert.Contains("readonly AIMED_BIN=\"/opt/aimed/current/bin/aimed\"", launcherText, StringComparison.Ordinal);
        Assert.Contains("readonly AIMED_SERVICE_USER=\"aimed-svc\"", launcherText, StringComparison.Ordinal);
        Assert.Contains("readonly INSTALL_ROOT=\"/opt/aimed\"", installerText, StringComparison.Ordinal);
        Assert.Contains("readonly CURRENT_LINK=\"${INSTALL_ROOT}/current\"", installerText, StringComparison.Ordinal);
        Assert.Contains("readonly SERVICE_USER=\"aimed-svc\"", installerText, StringComparison.Ordinal);
        Assert.Contains("readonly KEEP_RELEASES=3", installerText, StringComparison.Ordinal);
        Assert.Contains("--rollback", installerText, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", installerText, StringComparison.Ordinal);
        Assert.Contains("copilot-state", installerText, StringComparison.Ordinal);
        Assert.Contains("--service-user", installerText, StringComparison.Ordinal);
        Assert.Contains("ProtectHome=", installerText, StringComparison.Ordinal);
        Assert.Contains("service-user.conf", launcherText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ControlPlaneRepository_UpdateAccountPreferredLanguage_PersistsValidTags_AndEnforcesBounds_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string vaultDir = _workspace.CreateChildDirectory("control-preferred-lang");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        var repo = new SqliteControlPlaneRepository(factory);
        DateTimeOffset t0 = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(t0);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await repo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(t0), "Language User", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", t0),
            ct).ConfigureAwait(true);

        foreach (string validTag in new[] { "uk", "de", "pt-BR", "zh-Hans" })
        {
            _workspace.Clock.Advance(TimeSpan.FromSeconds(5));
            DateTimeOffset updatedAt = _workspace.Clock.GetUtcNow();
            AccountRecord updated = await repo.UpdateAccountPreferredLanguageAsync(userId, validTag, updatedAt, ct).ConfigureAwait(true);
            Assert.Equal(validTag, updated.PreferredLanguageTag);
            Assert.Equal(updatedAt, updated.UpdatedAtUtc);

            AccountRecord? reloaded = await repo.GetAccountByIdAsync(userId, ct).ConfigureAwait(true);
            Assert.Equal(validTag, reloaded?.PreferredLanguageTag);
        }

        _ = await Assert.ThrowsAsync<ArgumentException>(() =>
            repo.UpdateAccountPreferredLanguageAsync(userId, "   ", t0, ct)).ConfigureAwait(true);
        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repo.UpdateAccountPreferredLanguageAsync(userId, "x", t0, ct)).ConfigureAwait(true);
        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repo.UpdateAccountPreferredLanguageAsync(userId, "en-x-oversized-tag-123", t0, ct)).ConfigureAwait(true);
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.UpdateAccountPreferredLanguageAsync(UuidV7.NewUuidV7(t0.AddMinutes(1)), "de", t0, ct)).ConfigureAwait(true);
    }

    private async Task<(Guid UserId, string InviteToken)> CreateUserViaCliJsonAsync(
        string dataRoot,
        string displayName,
        int ttlMinutes,
        IReadOnlyDictionary<string, string?> env)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await CliApplication.RunAsync(
            ["--data-root", dataRoot, "--json", "user", "create", "--display-name", displayName, "--ttl-minutes", ttlMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            stdout,
            stderr,
            env,
            _workspace.Clock).ConfigureAwait(false);
        Assert.Equal(0, exit);

        using JsonDocument doc = JsonDocument.Parse(stdout.ToString().Trim());
        Guid userId = Guid.ParseExact(doc.RootElement.GetProperty("userId").GetString()!, "D");
        string onboardingUrl = doc.RootElement.GetProperty("onboardingUrl").GetString()!;
        int startIdx = onboardingUrl.IndexOf("?start=", StringComparison.Ordinal);
        string token = onboardingUrl[(startIdx + "?start=".Length)..];
        return (userId, token);
    }

    private static Task CompleteSelfOnboardingViaDispatcherAsync(
        BotUpdateDispatcher dispatcher,
        long chatId,
        long senderId,
        string inviteToken,
        string dobIso,
        string sexCallback,
        long startUpdateId)
    {
        _ = dobIso;
        _ = sexCallback;
        return dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            UpdateId: startUpdateId,
            ChatId: chatId,
            IsPrivateChat: true,
            SenderUserId: senderId,
            MessageThreadId: 0,
            Text: $"/start {inviteToken}",
            MessageId: 10));
    }

    private async Task<int> RunCliCodeOnlyAsync(string[] args, IReadOnlyDictionary<string, string?> env)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        return await CliApplication.RunAsync(args, stdout, stderr, env, _workspace.Clock).ConfigureAwait(false);
    }

    private async Task<int> RunCliDoctorAsync(
        IReadOnlyDictionary<string, string?> env,
        HttpMessageHandler handler,
        Azure.Core.TokenCredential? credential)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        return await CliApplication.RunAsync(["doctor"], stdout, stderr, env, _workspace.Clock, handler, credential).ConfigureAwait(false);
    }

    private static RecordingHttpMessageHandler CreateHealthyDoctorHttpHandler() =>
        new(req =>
        {
            string uri = req.RequestUri?.ToString() ?? string.Empty;
            if (uri.Contains("/getMe", StringComparison.Ordinal))
            {
                return RecordingHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK,
                    $"{{\"ok\":true,\"result\":{{\"id\":999001,\"is_bot\":true,\"username\":\"{TestConstants.DefaultBotUsername}\",\"has_topics_enabled\":true}}}}");
            }

            if (uri.Contains("/getWebhookInfo", StringComparison.Ordinal))
            {
                return RecordingHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK,
                    "{\"ok\":true,\"result\":{\"url\":\"\",\"pending_update_count\":0}}");
            }

            return RecordingHttpMessageHandler.JsonResponse(
                HttpStatusCode.OK,
                "{\"object\":\"list\",\"data\":[{\"id\":\"gpt-5.3-codex\"},{\"id\":\"gpt-5.6-luna\"}]}");
        });

    private static async Task<byte[]> ReadPrefixBytesAsync(string path, int count)
    {
        byte[] buffer = new byte[count];
        FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        await using (fs.ConfigureAwait(false))
        {
            int read = await fs.ReadAsync(buffer).ConfigureAwait(false);
            return buffer[..read];
        }
    }

    [Theory]
    [Trait("Tier", "Unit")]
    [InlineData("AIMED__INFERENCE__MODE", "bogus")]
    [InlineData("AIMED__INFERENCE__AUTH", "bogus")]
    [InlineData("AIMED__INFERENCE__WIREAPI", "bogus")]
    [InlineData("AIMED__INFERENCE__ALLOWLOOPBACKHTTP", "notabool")]
    [InlineData("AIMED__INFERENCE__VERIFIERAUTH", "bogus")]
    public async Task BotHostCommandLine_InvalidInferenceEnvironmentVariables_FailClosedWithExitConfigurationError_Async(
        string invalidEnvVarName,
        string invalidValue)
    {
        ArgumentNullException.ThrowIfNull(invalidEnvVarName);
        string isolatedVaultDir = Path.Combine(_workspace.DataRoot, $"fail-closed-{invalidEnvVarName.ToUpperInvariant()}");
        var env = _workspace.CreateCliEnvironment(includeDataRoot: false, includeBotToken: true);
        env[invalidEnvVarName] = invalidValue;

        Assert.Throws<FormatException>(() => BotHostCommandLine.BindCredentialsAndInferenceOptions(env));

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = await BotHostCommandLine.RunAsync(
            ["--data-root", isolatedVaultDir],
            output: stdout,
            error: stderr,
            environmentOverride: env,
            timeProvider: _workspace.Clock,
            cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(BotHostCommandLine.ExitConfigurationError, exitCode);
        Assert.Equal(3, exitCode);
        Assert.Contains(invalidEnvVarName, stderr.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(isolatedVaultDir, "control.db")));
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task DeterministicPdfExtractor_OversizedFlateStreamExceeding16MiBCap_ThrowsInvalidDataExceptionSafely_Async()
    {
        int overCapLength = DeterministicPdfExtractor.MaxDecompressedStreamBytes + 4096;
        byte[] zlibBombPdf = BuildSyntheticFlateBombPdfBytes(overCapLength, useZLibWrapper: true);
        byte[] deflateBombPdf = BuildSyntheticFlateBombPdfBytes(overCapLength, useZLibWrapper: false);
        Assert.True(zlibBombPdf.Length < 512 * 1024, "Compressed Flate bomb fixture should remain compact in memory.");

        var extractor = new DeterministicPdfExtractor(timeProvider: _workspace.Clock);
        InvalidDataException zlibEx = await Assert.ThrowsAsync<InvalidDataException>(() =>
            extractor.ExtractAsync(zlibBombPdf, TestContext.Current.CancellationToken)).ConfigureAwait(true);
        Assert.Contains(DeterministicPdfExtractor.MaxDecompressedStreamBytes.ToString(CultureInfo.InvariantCulture), zlibEx.Message, StringComparison.Ordinal);

        InvalidDataException deflateEx = await Assert.ThrowsAsync<InvalidDataException>(() =>
            extractor.ExtractAsync(deflateBombPdf, TestContext.Current.CancellationToken)).ConfigureAwait(true);
        Assert.Contains(DeterministicPdfExtractor.MaxDecompressedStreamBytes.ToString(CultureInfo.InvariantCulture), deflateEx.Message, StringComparison.Ordinal);

        await VerifyDispatcherRejectsFlateBombUploadSafelyAsync(zlibBombPdf).ConfigureAwait(true);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void BotSecretRedactor_AndRedactingLoggerProvider_ScrubSqlCipherHexPassword_ApimKey_AndMasterKeyBase64()
    {
        const string hexKeySecret = "deadbeefcafebabe0123456789abcdef0123456789abcdef0123456789abcdef";
        const string apimSecret = "TEST_REDACTED_APIM_SUBSCRIPTION_SECRET_VALUE";
        const string envMasterKeySecret = "TEST_REDACTED_ENV_MASTERKEY_BASE64_VALUE==";
        Span<byte> syntheticKeyBytes = stackalloc byte[VaultKeyManager.KeySizeBytes];
        for (int i = 0; i < syntheticKeyBytes.Length; i++)
        {
            syntheticKeyBytes[i] = (byte)(0xA0 + i);
        }

        string dynamicTestMasterKeyBase64 = Convert.ToBase64String(syntheticKeyBytes);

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
        var redactor = new BotSecretRedactor(tgOptions, infOptions, [dynamicTestMasterKeyBase64]);

        string rawDiagnostic =
            $"Conn='Data Source=medical.db;Password=x'{hexKeySecret}';' " +
            $"Header ocp-apim-subscription-key: {apimSecret} " +
            $"Query ocp-apim-subscription-key={apimSecret} " +
            $"Env AIMED__MASTERKEYBASE64={envMasterKeySecret} " +
            $"Literal={Uri.EscapeDataString(dynamicTestMasterKeyBase64)}";

        string scrubbed = redactor.Redact(rawDiagnostic);
        AssertContainsNoRawSecrets(scrubbed, hexKeySecret, apimSecret, envMasterKeySecret, dynamicTestMasterKeyBase64);
        Assert.Contains("Password=[REDACTED]", scrubbed, StringComparison.Ordinal);
        Assert.Contains("ocp-apim-subscription-key=[REDACTED]", scrubbed, StringComparison.Ordinal);
        Assert.Contains("AIMED__MASTERKEYBASE64=[REDACTED]", scrubbed, StringComparison.Ordinal);

        VerifyRedactingLoggerProviderPipeline(redactor, rawDiagnostic, hexKeySecret, apimSecret, envMasterKeySecret, dynamicTestMasterKeyBase64);
    }

    [Fact]
    public async Task VaultKeyManager_PerAccountVaultKdfSalt_DerivesDistinctDatabaseAndBlobKeys_AndPersistsInControlDb_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("per-account-kdf-salt");
        byte[] masterKey = RandomNumberGenerator.GetBytes(VaultKeyManager.KeySizeBytes);
        using var keyManager = new VaultKeyManager(vaultDir, explicitMasterKey: masterKey);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);
        var controlRepo = new SqliteControlPlaneRepository(factory);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userA = UuidV7.NewUuidV7(now);
        Guid userB = UuidV7.NewUuidV7(now.AddSeconds(1));
        ReadOnlyMemory<byte> saltA = VaultKeyManager.GenerateAccountSalt();
        ReadOnlyMemory<byte> saltB = VaultKeyManager.GenerateAccountSalt();
        Assert.False(saltA.Span.SequenceEqual(saltB.Span));

        GeneratedInviteToken inviteA = InviteTokenGenerator.Generate();
        GeneratedInviteToken inviteB = InviteTokenGenerator.Generate();
        _ = await controlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userA, UuidV7.NewUuidV7(now), "Salted User A", saltA, inviteA.TokenSha256, 30, "en", now),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        _ = await controlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userB, UuidV7.NewUuidV7(now), "Salted User B", saltB, inviteB.TokenSha256, 30, "en", now),
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        VerifyPerAccountSaltKeyIsolation(keyManager, userA, userB, saltA, saltB);

        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userA, factory, _workspace.Clock, TestContext.Current.CancellationToken).ConfigureAwait(true);
        string dbPathA = keyManager.GetUserMedicalDatabasePath(userA);
        ReadOnlyMemory<byte> wrongSaltKeyForSameUser = keyManager.DeriveMedicalDatabaseKey(userA, saltB.Span);
        ReadOnlyMemory<byte> userBKey = keyManager.DeriveMedicalDatabaseKey(userB);

        await Assert.ThrowsAsync<CryptographicException>(() =>
            SqlCipherConnectionFactory.OpenEncryptedConnectionAsync(dbPathA, wrongSaltKeyForSameUser, TestContext.Current.CancellationToken)).ConfigureAwait(true);
        await Assert.ThrowsAsync<CryptographicException>(() =>
            SqlCipherConnectionFactory.OpenEncryptedConnectionAsync(dbPathA, userBKey, TestContext.Current.CancellationToken)).ConfigureAwait(true);
    }

    private static byte[] BuildSyntheticFlateBombPdfBytes(int uncompressedLength, bool useZLibWrapper)
    {
        byte[] compressedPayload;
        using (var compressedBuffer = new MemoryStream())
        {
            using (Stream compressor = useZLibWrapper
                ? new ZLibStream(compressedBuffer, CompressionLevel.Fastest, leaveOpen: true)
                : new DeflateStream(compressedBuffer, CompressionLevel.Fastest, leaveOpen: true))
            {
                byte[] chunk = new byte[16 * 1024];
                Array.Fill(chunk, (byte)' ');
                int remaining = uncompressedLength;
                while (remaining > 0)
                {
                    int step = Math.Min(chunk.Length, remaining);
                    compressor.Write(chunk, 0, step);
                    remaining -= step;
                }
            }

            compressedPayload = compressedBuffer.ToArray();
        }

        byte[] header = Encoding.ASCII.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"%PDF-1.7\n1 0 obj\n<< /Length {compressedPayload.Length} /Filter /FlateDecode >>\nstream\n"));
        byte[] footer = "\nendstream\nendobj\n%%EOF\n"u8.ToArray();

        using var pdf = new MemoryStream(header.Length + compressedPayload.Length + footer.Length);
        pdf.Write(header);
        pdf.Write(compressedPayload);
        pdf.Write(footer);
        return pdf.ToArray();
    }

    private async Task VerifyDispatcherRejectsFlateBombUploadSafelyAsync(byte[] zlibBombPdf)
    {
        string bombVault = _workspace.CreateChildDirectory("flate-bomb-dispatcher");
        using var keyManager = new VaultKeyManager(bombVault);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(false);

        using var logSink = new RecordingLoggerProvider();
        using var loggerFactory = new LoggerFactory([logSink]);
        using var graph = new DisposableHostGraph(
            keyManager,
            factory,
            _workspace.Clock,
            logger: loggerFactory.CreateLogger<BotUpdateDispatcher>());
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Bomb Guard User", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            CancellationToken.None).ConfigureAwait(false);

        await CompleteSelfOnboardingViaDispatcherAsync(graph.Dispatcher, 7555L, 7555L, invite.PlaintextToken, "1988-07-19", "onb:sex:m", startUpdateId: 1).ConfigureAwait(false);
        TopicPatientRouteRecord selfRoute = (await graph.ControlRepo.ListTopicRoutesByUserAsync(userId, CancellationToken.None).ConfigureAwait(false))
            .Single(static r => r.TopicPurpose == TopicPurpose.Clinical);
        graph.Transport.RegisterDownloadableFile("flate-bomb-id", zlibBombPdf);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            10,
            7555L,
            true,
            7555L,
            selfRoute.MessageThreadId,
            MessageId: 500,
            DocumentAttachment: new BotDocumentAttachment("flate-bomb-id", "bomb.pdf", "application/pdf", zlibBombPdf.Length))).ConfigureAwait(false);

        Assert.Contains(
            logSink.Entries,
            static e => e.Level == LogLevel.Error && e.Message.Contains(nameof(InvalidDataException), StringComparison.Ordinal));
        Assert.Equal(BotLocalizedTextCatalog.TurnProcessingErrorMessage("en"), graph.Transport.SentTexts[^1].Text);
        EmojiToneGuard.AssertZeroEmojis(graph.Transport.SentTexts[^1].Text, "FlateBombErrorReply");
        Assert.DoesNotContain((7555L, 500), graph.Transport.DeletedMessages);

        string blobsDir = Path.Combine(keyManager.GetUserVaultDirectoryPath(userId), "blobs");
        if (Directory.Exists(blobsDir))
        {
            Assert.Empty(Directory.EnumerateFiles(blobsDir, "*.enc"));
        }

        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, selfRoute.PatientId, PatientRelationship.Self, 7555L, selfRoute.MessageThreadId, new DateOnly(1988, 7, 19), SexAtBirth.Male, "en"),
            factory);
        Assert.Empty(await scope.GetLabObservationsAsync(null, null, null, 20, CancellationToken.None).ConfigureAwait(false));
        Assert.Empty(await scope.GetClinicalDocumentsAsync(20, CancellationToken.None).ConfigureAwait(false));
    }

    private static void VerifyRedactingLoggerProviderPipeline(
        BotSecretRedactor redactor,
        string rawDiagnostic,
        string hexKeySecret,
        string apimSecret,
        string envMasterKeySecret,
        string dynamicTestMasterKeyBase64)
    {
        using var innerSink = new RecordingLoggerProvider();
        var services = new ServiceCollection();
        services.AddSingleton(redactor);
        services.AddLogging();
        services.AddSingleton<ILoggerProvider>(innerSink);
        services.UseRedactingLoggerProviders();

        using ServiceProvider sp = services.BuildServiceProvider();
        ILogger logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("SecurityRedactionTest");
        var secretEx = new InvalidOperationException(
            $"Inner Password=x'{hexKeySecret}' ocp-apim-subscription-key={apimSecret} AIMED__MASTERKEYBASE64={envMasterKeySecret}");

        using (logger.BeginScope($"Scope Password=x'{hexKeySecret}' AIMED__MASTERKEYBASE64={dynamicTestMasterKeyBase64}"))
        {
            logger.Log(
                LogLevel.Error,
                new EventId(9001, "LeakProbe"),
                rawDiagnostic,
                secretEx,
                static (payload, _) => $"Failure diagnostic: {payload}");
        }

        CapturedLogEntry entry = Assert.Single(innerSink.Entries);
        AssertContainsNoRawSecrets(entry.Message, hexKeySecret, apimSecret, envMasterKeySecret, dynamicTestMasterKeyBase64);
        Assert.NotNull(entry.Exception);
        AssertContainsNoRawSecrets(entry.Exception.Message, hexKeySecret, apimSecret, envMasterKeySecret, dynamicTestMasterKeyBase64);
        string joinedScopes = string.Join(" | ", entry.Scopes);
        AssertContainsNoRawSecrets(joinedScopes, hexKeySecret, apimSecret, envMasterKeySecret, dynamicTestMasterKeyBase64);
    }

    private static void AssertContainsNoRawSecrets(string actual, params string[] forbiddenSecrets)
    {
        foreach (string secret in forbiddenSecrets)
        {
            Assert.DoesNotContain(secret, actual, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Uri.EscapeDataString(secret), actual, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void VerifyPerAccountSaltKeyIsolation(
        VaultKeyManager keyManager,
        Guid userA,
        Guid userB,
        ReadOnlyMemory<byte> saltA,
        ReadOnlyMemory<byte> saltB)
    {
        ReadOnlyMemory<byte> resolvedDbKeyA = keyManager.DeriveMedicalDatabaseKey(userA);
        ReadOnlyMemory<byte> resolvedDbKeyB = keyManager.DeriveMedicalDatabaseKey(userB);
        ReadOnlyMemory<byte> explicitDbKeyA = keyManager.DeriveMedicalDatabaseKey(userA, saltA.Span);
        ReadOnlyMemory<byte> alternateSaltDbKeyA = keyManager.DeriveMedicalDatabaseKey(userA, saltB.Span);
        ReadOnlyMemory<byte> legacyUnsaltedDbKeyA = keyManager.DeriveMedicalDatabaseKey(userA, ReadOnlySpan<byte>.Empty);

        Assert.True(resolvedDbKeyA.Span.SequenceEqual(explicitDbKeyA.Span));
        Assert.False(resolvedDbKeyA.Span.SequenceEqual(resolvedDbKeyB.Span));
        Assert.False(explicitDbKeyA.Span.SequenceEqual(alternateSaltDbKeyA.Span));
        Assert.False(explicitDbKeyA.Span.SequenceEqual(legacyUnsaltedDbKeyA.Span));

        ReadOnlyMemory<byte> resolvedBlobKeyA = keyManager.DeriveBlobEncryptionKey(userA);
        ReadOnlyMemory<byte> resolvedBlobKeyB = keyManager.DeriveBlobEncryptionKey(userB);
        ReadOnlyMemory<byte> alternateSaltBlobKeyA = keyManager.DeriveBlobEncryptionKey(userA, saltB.Span);
        Assert.True(resolvedBlobKeyA.Span.SequenceEqual(keyManager.DeriveBlobEncryptionKey(userA, saltA.Span).Span));
        Assert.False(resolvedBlobKeyA.Span.SequenceEqual(resolvedBlobKeyB.Span));
        Assert.False(resolvedBlobKeyA.Span.SequenceEqual(alternateSaltBlobKeyA.Span));
        Assert.False(resolvedBlobKeyA.Span.SequenceEqual(resolvedDbKeyA.Span));
    }

    [Fact]
    public async Task LegacyV1UserVaultUpgrade_Doctor_BotHostStartupInitializer_AndCallbackWizardTrainerDispatch_UpgradeSeamlesslyToV2_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        // 1. Verify `aimed doctor` upgrades a v0.1.1 (schema v1) user vault in-place and exits 0.
        string doctorVault = _workspace.CreateChildDirectory("v1-upgrade-doctor");
        var doctorEnv = _workspace.CreateCliEnvironment(includeDataRoot: false, includeBotToken: true);
        doctorEnv["AIMED__DATAROOT"] = doctorVault;
        (Guid doctorUserId, Guid doctorPatientId) = await SeedLegacyV1UserVaultAsync(doctorVault, 9101L, "Legacy Doctor User", ct).ConfigureAwait(true);

        using RecordingHttpMessageHandler healthyHandler = CreateHealthyDoctorHttpHandler();
        Assert.Equal(1L, await ReadMedicalVaultSchemaVersionAsync(doctorVault, doctorUserId, ct).ConfigureAwait(true));
        Assert.Equal(0, await RunCliDoctorAsync(doctorEnv, healthyHandler, credential: null).ConfigureAwait(true));
        Assert.Equal((long)MedicalVaultSchemaMigrator.CurrentVersion, await ReadMedicalVaultSchemaVersionAsync(doctorVault, doctorUserId, ct).ConfigureAwait(true));

        using (var doctorKm = new VaultKeyManager(doctorVault))
        {
            var doctorRepo = new SqliteMedicalVaultRepository(new SqlCipherConnectionFactory(doctorKm), _workspace.Clock);
            PatientProfile? upgradedProfile = await doctorRepo.GetPatientByIdAsync(doctorUserId, doctorPatientId, ct).ConfigureAwait(true);
            Assert.NotNull(upgradedProfile);
            Assert.True(upgradedProfile.IsDemographicsConfirmed);
        }

        // 2. Verify `BotHostStartupInitializer.InitializeAsync` upgrades existing v1 user vaults at daemon startup.
        string startupVault = _workspace.CreateChildDirectory("v1-upgrade-startup");
        (Guid startupUserId, Guid startupPatientId) = await SeedLegacyV1UserVaultAsync(startupVault, 9102L, "Legacy Startup User", ct).ConfigureAwait(true);
        Assert.Equal(1L, await ReadMedicalVaultSchemaVersionAsync(startupVault, startupUserId, ct).ConfigureAwait(true));

        using (var startupKm = new VaultKeyManager(startupVault))
        {
            var startupFactory = new SqlCipherConnectionFactory(startupKm);
            var hostOpts = Options.Create(new AiMedHostOptions
            {
                DataRoot = startupVault,
                InviteTtlMinutes = 30,
                CopilotTelemetryDisabled = true,
            });
            var initializer = new BotHostStartupInitializer(startupFactory, hostOpts, _workspace.Clock);
            await initializer.InitializeAsync(ct).ConfigureAwait(true);

            var startupRepo = new SqliteMedicalVaultRepository(startupFactory, _workspace.Clock);
            PatientProfile? migratedStartupPatient = await startupRepo.GetPatientByIdAsync(startupUserId, startupPatientId, ct).ConfigureAwait(true);
            Assert.NotNull(migratedStartupPatient);
            Assert.Equal((long)MedicalVaultSchemaMigrator.CurrentVersion, await ReadMedicalVaultSchemaVersionAsync(startupVault, startupUserId, ct).ConfigureAwait(true));
        }

        // 3. Verify callback dispatch (`chart:*`), trainer upload refusal, and active dependant wizard replies upgrade v1 vaults before querying.
        await VerifyDispatcherPathsUpgradeLegacyV1VaultsAsync(ct).ConfigureAwait(true);
    }

    private async Task VerifyDispatcherPathsUpgradeLegacyV1VaultsAsync(CancellationToken ct)
    {
        string dispatchVault = _workspace.CreateChildDirectory("v1-upgrade-dispatch");
        (Guid callbackUserId, _) = await SeedLegacyV1UserVaultAsync(dispatchVault, 9103L, "Legacy Callback User", ct).ConfigureAwait(false);
        (Guid trainerUserId, Guid trainerPatientId) = await SeedLegacyV1UserVaultAsync(dispatchVault, 9104L, "Legacy Trainer User", ct).ConfigureAwait(false);
        (Guid wizardUserId, _) = await SeedLegacyV1UserVaultAsync(dispatchVault, 9105L, "Legacy Wizard User", ct).ConfigureAwait(false);

        using var keyManager = new VaultKeyManager(dispatchVault);
        var factory = new SqlCipherConnectionFactory(keyManager);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        _ = await graph.ControlRepo.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(UuidV7.NewUuidV7(now), trainerUserId, 9104L, 222, trainerPatientId, PatientRelationship.Self, TopicPurpose.PersonalTrainer, now),
            ct).ConfigureAwait(false);

        Assert.Equal(1L, await ReadMedicalVaultSchemaVersionAsync(dispatchVault, callbackUserId, ct).ConfigureAwait(false));
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            UpdateId: 501,
            ChatId: 9103L,
            IsPrivateChat: true,
            SenderUserId: 9103L,
            MessageThreadId: 111,
            CallbackQueryId: "cb-v1-chart",
            CallbackData: "chart:2345-7"), ct).ConfigureAwait(false);
        Assert.Contains("cb-v1-chart", graph.Transport.AnsweredCallbackIds, StringComparer.Ordinal);
        Assert.Equal((long)MedicalVaultSchemaMigrator.CurrentVersion, await ReadMedicalVaultSchemaVersionAsync(dispatchVault, callbackUserId, ct).ConfigureAwait(false));

        Assert.Equal(1L, await ReadMedicalVaultSchemaVersionAsync(dispatchVault, trainerUserId, ct).ConfigureAwait(false));
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            UpdateId: 502,
            ChatId: 9104L,
            IsPrivateChat: true,
            SenderUserId: 9104L,
            MessageThreadId: 222,
            Text: "Please check this PDF",
            DocumentAttachment: new BotDocumentAttachment("v1-tr-pdf", "labs.pdf", "application/pdf", 128)), ct).ConfigureAwait(false);
        Assert.Contains("Legacy Trainer User", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        Assert.Equal((long)MedicalVaultSchemaMigrator.CurrentVersion, await ReadMedicalVaultSchemaVersionAsync(dispatchVault, trainerUserId, ct).ConfigureAwait(false));

        // Seed DependantWizard via `dep:new` callback? Wait — trigger via `/dependant` first? `/dependant` migrates, so seed via `dep:new` or downgrade right before wizard final step!
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(503, 9105L, true, 9105L, 111, "/dependant"), ct).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(504, 9105L, true, 9105L, 111, "Eva Legacy"), ct).ConfigureAwait(false);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(505, 9105L, true, 9105L, 111, "2016-05-10"), ct).ConfigureAwait(false);
        await DowngradeExistingVaultToV1Async(factory, wizardUserId, ct).ConfigureAwait(false);
        Assert.Equal(1L, await ReadMedicalVaultSchemaVersionAsync(dispatchVault, wizardUserId, ct).ConfigureAwait(false));

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(506, 9105L, true, 9105L, 111, "female"), ct).ConfigureAwait(false);
        Assert.Equal((long)MedicalVaultSchemaMigrator.CurrentVersion, await ReadMedicalVaultSchemaVersionAsync(dispatchVault, wizardUserId, ct).ConfigureAwait(false));
        IReadOnlyList<PatientProfile> wizardHousehold = await graph.VaultRepo.ListHouseholdPatientsAsync(wizardUserId, includeArchived: false, ct).ConfigureAwait(false);
        Assert.Contains(wizardHousehold, static p => string.Equals(p.DisplayName, "Eva Legacy", StringComparison.Ordinal));
    }

    private async Task<(Guid UserId, Guid SelfPatientId)> SeedLegacyV1UserVaultAsync(
        string dataRoot,
        long telegramId,
        string displayName,
        CancellationToken ct)
    {
        using var keyManager = new VaultKeyManager(dataRoot);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(false);
        CliProvisioningCommands.EnsureAuxiliaryDirectories(dataRoot);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now.AddMilliseconds(telegramId % 1000));
        Guid selfPatientId = UuidV7.NewUuidV7(now.AddMilliseconds((telegramId % 1000) + 1));
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();

        var controlRepo = new SqliteControlPlaneRepository(factory);
        _ = await controlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), displayName, VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            ct).ConfigureAwait(false);
        _ = await controlRepo.RedeemInviteAtomicallyAsync(
            invite.TokenSha256, UuidV7.NewUuidV7(now.AddSeconds(1)), telegramId, telegramId, now.AddSeconds(1), ct).ConfigureAwait(false);
        _ = await controlRepo.ActivateAccountOnboardingAsync(
            new ActivateAccountOnboardingRequest(userId, selfPatientId, UuidV7.NewUuidV7(now.AddSeconds(2)), telegramId, "en", now.AddSeconds(2), ClinicalMessageThreadId: 111),
            ct).ConfigureAwait(false);

        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userId, factory, _workspace.Clock, ct).ConfigureAwait(false);
        await DowngradeExistingVaultToV1Async(factory, userId, ct, (selfPatientId, displayName, now)).ConfigureAwait(false);
        return (userId, selfPatientId);
    }

    private const string DowngradeV2ToV1Sql = """
        PRAGMA foreign_keys = OFF;

        DROP TABLE IF EXISTS clinical_documents;
        CREATE TABLE clinical_documents (
            document_id             TEXT    NOT NULL PRIMARY KEY
                                    CHECK (length(document_id) = 36 AND document_id = lower(document_id)),
            patient_id              TEXT    NOT NULL,
            blob_id                 TEXT    NOT NULL UNIQUE
                                    CHECK (length(blob_id) = 36 AND blob_id = lower(blob_id)),
            blob_sha256_hex         TEXT    NOT NULL
                                    CHECK (
                                        length(blob_sha256_hex) = 64
                                        AND blob_sha256_hex = lower(blob_sha256_hex)
                                        AND blob_sha256_hex NOT GLOB '*[^0-9a-f]*'
                                    ),
            blob_relative_path      TEXT    NOT NULL UNIQUE
                                    CHECK (blob_relative_path = 'blobs/' || blob_id || '.enc' AND blob_relative_path NOT LIKE '%..%'),
            blob_encryption_alg     TEXT    NOT NULL DEFAULT 'AES-256-GCM'
                                    CHECK (blob_encryption_alg = 'AES-256-GCM'),
            blob_size_bytes         INTEGER NOT NULL CHECK (blob_size_bytes > 0),
            mime_type               TEXT    NOT NULL DEFAULT 'application/pdf'
                                    CHECK (mime_type IN ('application/pdf', 'image/png', 'image/jpeg', 'image/webp', 'image/tiff')),
            original_filename       TEXT    NOT NULL,
            document_kind           TEXT    NOT NULL
                                    CHECK (document_kind IN (
                                        'lab_report',
                                        'imaging_report',
                                        'discharge_summary',
                                        'specialist_consult',
                                        'prescription_record',
                                        'vaccination_record',
                                        'other'
                                    )),
            verification_state      TEXT    NOT NULL DEFAULT 'verified'
                                    CHECK (verification_state IN ('quarantine', 'verified', 'rejected')),
            language_tag            TEXT    NOT NULL
                                    CHECK (length(language_tag) BETWEEN 2 AND 16),
            source_facility_name    TEXT,
            specimen_or_exam_at_utc TEXT,
            reported_at_utc         TEXT,
            extraction_model_id     TEXT    NOT NULL,
            extraction_confidence   REAL    NOT NULL
                                    CHECK (extraction_confidence >= 0.0 AND extraction_confidence <= 1.0),
            identity_match_mode     TEXT
                                    CHECK (identity_match_mode IS NULL OR identity_match_mode IN (
                                        'exact_match',
                                        'normalized_script_match',
                                        'rerouted_exact_match',
                                        'user_confirmed_name_alias',
                                        'user_confirmed_missing_header'
                                    )),
            extracted_header_name   TEXT,
            extracted_header_dob    TEXT,
            ingested_at_utc         TEXT    NOT NULL,
            CHECK (verification_state != 'verified' OR identity_match_mode IS NOT NULL),
            UNIQUE (patient_id, blob_sha256_hex),
            UNIQUE (patient_id, document_id),
            FOREIGN KEY (patient_id) REFERENCES patients(patient_id) ON DELETE RESTRICT
        ) STRICT;

        CREATE INDEX ix_clinical_documents_patient_time
            ON clinical_documents(patient_id, specimen_or_exam_at_utc DESC, ingested_at_utc DESC);

        CREATE TABLE patients_v1_tmp (
            patient_id                     TEXT    NOT NULL PRIMARY KEY
                                           CHECK (length(patient_id) = 36 AND patient_id = lower(patient_id)),
            relationship                   TEXT    NOT NULL
                                           CHECK (relationship IN ('self', 'child', 'dependant')),
            display_name                   TEXT    NOT NULL
                                           CHECK (length(trim(display_name)) BETWEEN 1 AND 120),
            legal_full_name                TEXT    NOT NULL
                                           CHECK (length(trim(legal_full_name)) BETWEEN 1 AND 200),
            verified_name_aliases_json     TEXT    NOT NULL DEFAULT '[]'
                                           CHECK (json_valid(verified_name_aliases_json) AND json_type(verified_name_aliases_json) = 'array'),
            sex_at_birth                   TEXT    NOT NULL
                                           CHECK (sex_at_birth IN ('female', 'male', 'intersex')),
            date_of_birth                  TEXT    NOT NULL
                                           CHECK (
                                               length(date_of_birth) = 10
                                               AND date_of_birth GLOB '[1-2][0-9][0-9][0-9]-[0-1][0-9]-[0-3][0-9]'
                                               AND date(date_of_birth) IS date_of_birth
                                           ),
            gestational_age_at_birth_weeks REAL,
            known_allergies_json           TEXT    NOT NULL DEFAULT '[]'
                                           CHECK (json_valid(known_allergies_json) AND json_type(known_allergies_json) = 'array'),
            chronic_conditions_json        TEXT    NOT NULL DEFAULT '[]'
                                           CHECK (json_valid(chronic_conditions_json) AND json_type(chronic_conditions_json) = 'array'),
            is_archived                    INTEGER NOT NULL DEFAULT 0
                                           CHECK (is_archived IN (0, 1)),
            created_at_utc                 TEXT    NOT NULL,
            updated_at_utc                 TEXT    NOT NULL
        ) STRICT;

        INSERT INTO patients_v1_tmp
        SELECT patient_id, relationship, display_name, legal_full_name, verified_name_aliases_json,
               sex_at_birth, date_of_birth, gestational_age_at_birth_weeks,
               known_allergies_json, chronic_conditions_json, is_archived, created_at_utc, updated_at_utc
        FROM patients;

        DROP TABLE patients;
        ALTER TABLE patients_v1_tmp RENAME TO patients;

        CREATE UNIQUE INDEX ux_patients_single_active_self
            ON patients(relationship)
            WHERE relationship = 'self' AND is_archived = 0;

        DELETE FROM schema_migrations WHERE version > 1;
        PRAGMA foreign_keys = ON;
        """;

    private static async Task DowngradeExistingVaultToV1Async(
        SqlCipherConnectionFactory factory,
        Guid userId,
        CancellationToken ct,
        (Guid PatientId, string DisplayName, DateTimeOffset NowUtc)? seedPatient = null)
    {
        SqliteConnection conn = await factory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = DowngradeV2ToV1Sql;
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (seedPatient is { } p)
            {
                using SqliteCommand insertCmd = conn.CreateCommand();
                insertCmd.CommandText = """
                    INSERT INTO patients (
                        patient_id, relationship, display_name, legal_full_name, verified_name_aliases_json,
                        sex_at_birth, date_of_birth, gestational_age_at_birth_weeks,
                        known_allergies_json, chronic_conditions_json, is_archived, created_at_utc, updated_at_utc
                    ) VALUES (
                        $pid, 'self', $name, $name, '[]',
                        'male', '1984-05-12', NULL,
                        '[]', '[]', 0, $now, $now
                    );
                    """;
                insertCmd.Parameters.AddWithValue("$pid", UuidV7.FormatCanonical(p.PatientId));
                insertCmd.Parameters.AddWithValue("$name", p.DisplayName);
                insertCmd.Parameters.AddWithValue("$now", p.NowUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
                await insertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<long> ReadMedicalVaultSchemaVersionAsync(string dataRoot, Guid userId, CancellationToken ct)
    {
        using var km = new VaultKeyManager(dataRoot);
        var factory = new SqlCipherConnectionFactory(km);
        SqliteConnection conn = await factory.OpenReadOnlyMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT coalesce(max(version), 0) FROM schema_migrations;";
            return (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
        }
    }
}
