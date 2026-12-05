using System.Buffers.Binary;
using System.Text;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Charts;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed class MultimodalClinicalVisionTests : IDisposable
{
    private readonly TempVaultWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task FacialSkinRashPhoto_StripsMetadata_RoutesThroughPrimaryVisionAndDermatology_AndDeliversGroundedAdvice_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string vaultDir = _workspace.CreateChildDirectory("vision-skin-rash");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        EvidenceChunk dermGuideline = CreateDermatologyGuidelineChunk();
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock, chunks: [dermGuideline]);
        using var agentTransport = CreateDermatologyVisionTransport(evidenceProvider, dermGuideline);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);

        (Guid userId, int clinicalThreadId) = await ProvisionUserAndResolveClinicalThreadAsync(graph, chatId: 8801L, ct).ConfigureAwait(true);
        byte[] photoWithExifText = await BuildPngWithInjectedMetadataAsync("GPS:50.0755N,14.4378E;Author:PetrSecret", ct).ConfigureAwait(true);
        Assert.Contains("GPS:50.0755N", Encoding.ASCII.GetString(photoWithExifText), StringComparison.Ordinal);

        graph.Transport.RegisterDownloadableFile("rash-photo-1", photoWithExifText);
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(
                UpdateId: 10,
                ChatId: 8801L,
                IsPrivateChat: true,
                SenderUserId: 8801L,
                MessageThreadId: clinicalThreadId,
                Text: "This red itchy rash appeared on my face yesterday, what should I do?",
                DocumentAttachment: new BotDocumentAttachment("rash-photo-1", "IMG_4821_Petr_GPS.png", "image/png", photoWithExifText.Length, IsPhotoAttachment: true)),
            ct).ConfigureAwait(true);

        AssertSanitizedVisionRequestsDispatched(agentTransport.CapturedRequests);
        string reply = graph.Transport.SentRichMessages[^1].Text;
        Assert.Contains("topical steroid", reply, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unavailable", reply, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFiles(vaultDir, "*.png", SearchOption.AllDirectories));
        await AssertStoredClinicalPhotoDocumentAsync(graph, factory, userId, clinicalThreadId, ct).ConfigureAwait(true);
    }

    private EvidenceChunk CreateDermatologyGuidelineChunk() =>
        StaticBiomedicalEvidenceProvider.CreateVerifiedChunk(
            EvidenceTier.PracticeGuideline,
            "AAD",
            "PMID:38112004",
            "American Academy of Dermatology Facial Dermatitis and Perioral Eruption Guideline",
            2025,
            "Facial Erythematous Papular Eruptions",
            "Evaluate acute facial papular rashes for contact irritants, topical corticosteroid rebound (perioral dermatitis), and mucosal or airway warning signs before initiating targeted barrier care.",
            _workspace.Clock.GetUtcNow());

    private static void AssertSanitizedVisionRequestsDispatched(IReadOnlyList<AgentTurnRequest> captured)
    {
        AgentTurnRequest[] visionRequests = captured.Where(static r => r.ImageAttachments is { Count: > 0 }).ToArray();
        Assert.True(visionRequests.Length >= 4);
        Assert.Contains(visionRequests, static r => r.Role == AgentRoleKind.ClinicalVisionIntake && r.ModelSlot == AgentModelSlot.PrimaryVision);
        Assert.Contains(visionRequests, static r => r.Role == AgentRoleKind.ClinicalTriageRouter && r.ModelSlot == AgentModelSlot.PrimaryVision);
        Assert.Contains(visionRequests, static r => r.Role == AgentRoleKind.SpecialistDermatology && r.ModelSlot == AgentModelSlot.PrimaryVision);
        Assert.Contains(visionRequests, static r => r.Role == AgentRoleKind.ClinicalSynthesis && r.ModelSlot == AgentModelSlot.PrimaryVision);

        foreach (AgentTurnRequest req in visionRequests)
        {
            AgentImageAttachment img = Assert.Single(req.ImageAttachments!);
            Assert.Equal("clinical-image-1.png", img.DisplayName);
            Assert.DoesNotContain("GPS:50.0755N", Encoding.ASCII.GetString(img.SanitizedBytes.Span), StringComparison.Ordinal);
            Assert.DoesNotContain("PetrSecret", Encoding.ASCII.GetString(img.SanitizedBytes.Span), StringComparison.Ordinal);
        }
    }

    private static async Task AssertStoredClinicalPhotoDocumentAsync(
        DisposableHostGraph graph,
        SqlCipherConnectionFactory factory,
        Guid userId,
        int clinicalThreadId,
        CancellationToken ct)
    {
        PatientProfile self = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, false, ct).ConfigureAwait(false));
        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, self.PatientId, PatientRelationship.Self, 8801L, clinicalThreadId, self.DateOfBirth, self.SexAtBirth, "en", self.IsDemographicsConfirmed),
            factory);
        ClinicalDocumentRecord storedPhotoDoc = Assert.Single(await scope.GetClinicalDocumentsAsync(10, ct).ConfigureAwait(false));
        Assert.Equal("image/png", storedPhotoDoc.MimeType);
        Assert.Contains("erythematous papular", storedPhotoDoc.ExtractedRedactedText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PhotographedLabReport_StagesHitlReview_AndNaturalLanguageYesCommitsObservations_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string vaultDir = _workspace.CreateChildDirectory("vision-lab-photo");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var agentTransport = new ScriptedCopilotAgentTransport((req, reqCt) =>
        {
            if (req.Role == AgentRoleKind.ClinicalVisionIntake)
            {
                return Task.FromResult<object>(new ClinicalVisionIntakeResultDto(
                    ImageKind: ClinicalVisionImageKind.ClinicalDocumentOrDevice,
                    VisualObservationSummary: "Printed laboratory biochemistry panel.",
                    HasVisibleUrgentWarningSign: false,
                    DetectedLanguageTag: "ru-RU",
                    SpecimenOrExamDateIso: "2026-11-25",
                    TableReadings:
                    [
                        new VisionExtractedReadingDto(1, "Biochemistry", "Глюкоза", "5,4", "ммоль/л", "3,9 - 5,6", "N", "2026-11-25"),
                    ]));
            }

            return ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, _workspace.Clock, reqCt);
        });

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: agentTransport);
        (Guid userId, int clinicalThreadId) = await ProvisionUserAndResolveClinicalThreadAsync(graph, chatId: 8802L, ct).ConfigureAwait(true);

        byte[] cleanPng = await BuildPngWithInjectedMetadataAsync("CameraTag", ct).ConfigureAwait(true);
        graph.Transport.RegisterDownloadableFile("lab-photo-1", cleanPng);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(
                20, 8802L, true, 8802L, clinicalThreadId,
                DocumentAttachment: new BotDocumentAttachment("lab-photo-1", "lab_photo.png", "image/png", cleanPng.Length, IsPhotoAttachment: true)),
            ct).ConfigureAwait(true);

        Assert.Contains("Глюкоза: 5,4 ммоль/л", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(21, 8802L, true, 8802L, clinicalThreadId, "Да"),
            ct).ConfigureAwait(true);

        PatientProfile self = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, false, ct).ConfigureAwait(true));
        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, self.PatientId, PatientRelationship.Self, 8802L, clinicalThreadId, self.DateOfBirth, self.SexAtBirth, "ru", self.IsDemographicsConfirmed),
            factory);
        IReadOnlyList<ActiveSeriesObservationRecord> active = await scope
            .QueryActiveSeriesObservationsAsync(null, null, null, int.MaxValue, ct)
            .ConfigureAwait(true);
        Assert.Single(active);
    }

    [Fact]
    public void PreEgressVisionPrivacyGate_StripsWebpExifAndXmpChunksInMemory()
    {
        byte[] webpWithMetadata = BuildMinimalWebpWithExifAndXmp("SecretExifPayload", "SecretXmpPayload");
        Assert.Contains("SecretExifPayload", Encoding.ASCII.GetString(webpWithMetadata), StringComparison.Ordinal);
        Assert.Contains("SecretXmpPayload", Encoding.ASCII.GetString(webpWithMetadata), StringComparison.Ordinal);

        Assert.True(PreEgressVisionPrivacyGate.TryStripMetadataInMemory(webpWithMetadata, out byte[] sanitized, out string mime));
        Assert.Equal("image/webp", mime);
        Assert.DoesNotContain("SecretExifPayload", Encoding.ASCII.GetString(sanitized), StringComparison.Ordinal);
        Assert.DoesNotContain("SecretXmpPayload", Encoding.ASCII.GetString(sanitized), StringComparison.Ordinal);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(sanitized.AsSpan(0, 4)));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(sanitized.AsSpan(8, 4)));
    }

    private ScriptedCopilotAgentTransport CreateDermatologyVisionTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        EvidenceChunk dermGuideline) =>
        new((req, ct) => req.Role switch
        {
            AgentRoleKind.ClinicalVisionIntake => Task.FromResult<object>(new ClinicalVisionIntakeResultDto(
                ClinicalVisionImageKind.PhysicalFindingOrSkin,
                "Localized erythematous papular facial rash around nasolabial fold sparing vermilion border; no mucosal lesions or angioedema visible.",
                HasVisibleUrgentWarningSign: false)),
            AgentRoleKind.ClinicalTriageRouter => Task.FromResult<object>(new ClinicalTriagePlanDto(
                false, null, [], false, null, [ClinicalSpecialistKind.DermatologyTrichology], ["facial papular dermatitis perioral steroid rebound"])),
            AgentRoleKind.SpecialistDermatology => Task.FromResult<object>(new SpecialistOpinionDto(
                ClinicalSpecialistKind.DermatologyTrichology,
                ["Erythematous papules sparing the vermilion border fit contact dermatitis or perioral dermatitis; avoid potent topical steroids on facial skin."],
                [], [], [], [dermGuideline.ChunkId],
                ["Have you applied any topical steroid creams, new sunscreen, or cosmetics in the past two weeks?"])),
            AgentRoleKind.ClinicalSynthesis => Task.FromResult<object>(BuildDermatologySynthesisAdvice(req.ScrubbedUserPrompt, dermGuideline)),
            _ => ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, _workspace.Clock, ct),
        });

    private static GroundedClinicalAdviceDto BuildDermatologySynthesisAdvice(
        string scrubbedPrompt,
        EvidenceChunk dermGuideline)
    {
        string docProvId = ExtractFirstDocProvenanceId(scrubbedPrompt);
        return new GroundedClinicalAdviceDto(
            DetectedLocale: "en",
            EmergencyEscalationTriggered: false,
            EmergencyEscalationBanner: null,
            Claims:
            [
                new ClinicalClaimDto(
                    UuidV7.NewUuidV7(),
                    ClinicalAdviceSection.Summary,
                    ClinicalClaimKind.PatientObservation,
                    "The attached facial photograph shows a localized erythematous papular rash without visible lip/tongue swelling or mucosal blistering, though 2D lighting cannot replace palpation.",
                    [],
                    [docProvId],
                    []),
                new ClinicalClaimDto(
                    UuidV7.NewUuidV7(),
                    ClinicalAdviceSection.ActionPlan,
                    ClinicalClaimKind.GuidelineRecommendation,
                    "Pause new facial cosmetics or harsh cleansers and avoid applying potent topical steroid creams to facial skin until evaluated by a clinician, as steroids can worsen perioral dermatitis.",
                    [],
                    [],
                    [dermGuideline.ChunkId],
                    [new EvidenceCitationDto(dermGuideline.SourceId, dermGuideline.ChunkId, dermGuideline.Tier, dermGuideline.CanonicalExternalId, dermGuideline.Title)]),
            ],
            ClarifyingQuestions: ["Did the rash start after any new skincare product, medication, or topical steroid cream, and is there any fever or eye discomfort?"],
            DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer("en", isPediatric: false));
    }

    private static string ExtractFirstDocProvenanceId(string prompt)
    {
        const string linePrefix = "- doc-";
        int idx = prompt.IndexOf(linePrefix, StringComparison.Ordinal);
        return idx >= 0 ? prompt.Substring(idx + 2, 4 + 36) : string.Empty;
    }

    private async Task<(Guid UserId, int ClinicalThreadId)> ProvisionUserAndResolveClinicalThreadAsync(
        DisposableHostGraph graph,
        long chatId,
        CancellationToken ct)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Anna Novak", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "en", now),
            ct).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(1, chatId, true, chatId, 0, $"/start {invite.PlaintextToken}"),
            ct).ConfigureAwait(false);

        int clinicalThreadId = graph.Transport.CreatedForumTopics
            .Single(t => t.ChatId == chatId && t.Title.StartsWith("General Physician", StringComparison.Ordinal))
            .ThreadId;
        return (userId, clinicalThreadId);
    }

    private static async Task<byte[]> BuildPngWithInjectedMetadataAsync(string metadataText, CancellationToken ct)
    {
        var chart = new InMemoryClinicalChartRenderer();
        DateTimeOffset t0 = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        ClinicalBiomarkerChartSpecDto spec = new(
            new LoincCode("718-7"),
            new UcumUnit("g/L"),
            "Sample",
            "Sub",
            "Date",
            "g/L",
            "en",
            [new ClinicalBiomarkerChartPointDto(t0, 145m, LabAbnormalityClassification.Normal)],
            []);
        byte[] basePng = (await chart.RenderBiomarkerChartPngAsync(spec, ct).ConfigureAwait(false)).ToArray();

        return InjectPngTextChunk(basePng, metadataText);
    }

    private static byte[] InjectPngTextChunk(byte[] basePng, string metadataText)
    {
        byte[] payload = Encoding.ASCII.GetBytes($"Comment\0{metadataText}");
        using MemoryStream ms = new();
        ms.Write(basePng.AsSpan(0, 8));
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBytes, (uint)payload.Length);
        ms.Write(lenBytes);
        ms.Write("tEXt"u8);
        ms.Write(payload);
        ms.Write([0, 0, 0, 0]);
        ms.Write(basePng.AsSpan(8));
        return ms.ToArray();
    }

    private static byte[] BuildMinimalWebpWithExifAndXmp(string exifPayload, string xmpPayload)
    {
        using MemoryStream body = new();
        body.Write("WEBP"u8);
        WriteRiffChunk(body, "VP8X", [0x0C, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        WriteRiffChunk(body, "VP8L", [0x2F, 0x00, 0x00, 0x00, 0x00]);
        WriteRiffChunk(body, "EXIF", Encoding.ASCII.GetBytes(exifPayload));
        WriteRiffChunk(body, "XMP ", Encoding.ASCII.GetBytes(xmpPayload));

        byte[] bodyBytes = body.ToArray();
        byte[] riff = new byte[8 + bodyBytes.Length];
        "RIFF"u8.CopyTo(riff);
        BinaryPrimitives.WriteUInt32LittleEndian(riff.AsSpan(4, 4), (uint)bodyBytes.Length);
        bodyBytes.CopyTo(riff.AsSpan(8));
        return riff;
    }

    private static void WriteRiffChunk(MemoryStream target, string fourCc, byte[] data)
    {
        target.Write(Encoding.ASCII.GetBytes(fourCc));
        Span<byte> sizeBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(sizeBuf, (uint)data.Length);
        target.Write(sizeBuf);
        target.Write(data);
        if ((data.Length & 1) == 1)
        {
            target.WriteByte(0);
        }
    }
}
