using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using AiMedical.Bot.Host.Routing;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Configuration;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Training;
using AiMedical.Grounding.Connectors;
using AiMedical.Grounding.Orchestration;
using AiMedical.Grounding.Security;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Inference;
using AiMedical.Harness.Localization;
using AiMedical.Harness.Security;
using AiMedical.Harness.Training;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Microsoft.Copilot;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

#pragma warning disable MCPSDK001 // Verifies SessionInferenceOptions / NamedProviderConfig contract for ADR-008 & ADR-010

[Trait("Tier", "Integration")]
public sealed class GroundingAndHarnessSafetyTests : IDisposable
{
    private readonly TempVaultWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    [Trait("Tier", "Unit")]
    public void OutboundPhiQueryFirewall_AndEvidenceHierarchyRanker_BlockPhiAndOrderPracticeGuidelinesFirst()
    {
        var firewall = new OutboundPhiQueryFirewall(["Jan Novák", "Eva Nováková"]);
        string[] blockedInputs =
        [
            "chronic kidney disease jan.novak@example.org",
            "thyroid panel +420 777 123 456",
            "creatinine clearance 1984-05-12",
            "creatinine clearance 12.05.1984",
            "thyroid panel 840512/0000",
            "Jan Novák elevated LDL cholesterol",
            "Расшифруй мои анализы крови на креатинин и глюкозу",
            "Prosím o zhodnocení krevních výsledků mého devítiletého syna",
        ];

        foreach (string blocked in blockedInputs)
        {
            Assert.False(firewall.ValidateRawSearchString(blocked).IsAllowed);
            Assert.Throws<PhiEgressBlockedException>(() => firewall.EnforceAndNormalizeString(blocked));
        }

        Assert.True(firewall.ValidateQuery(new BiomedicalEvidenceQuery("Graves disease biotin immunoassay interference guideline", [new LoincCode("3016-3")], [new RxCui("1592")], false, 5)).IsAllowed);
        Assert.Contains("LOINC 2160-0", firewall.ValidateQuery(new BiomedicalEvidenceQuery(string.Empty, [new LoincCode("2160-0")], [], true, 3)).NormalizedCanonicalQuery!, StringComparison.Ordinal);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        EvidenceChunk sysRev = StaticBiomedicalEvidenceProvider.CreateVerifiedChunk(EvidenceTier.SystematicReview, "PubMed", "PMID:1002", "Cochrane Systematic Review", 2025, "Abstract", "Systematic review excerpt.", now);
        EvidenceChunk pracGuide = StaticBiomedicalEvidenceProvider.CreateVerifiedChunk(EvidenceTier.PracticeGuideline, "KDIGO", "PMID:1001", "KDIGO Lipid Guideline", 2023, "Recommendations", "Practice guideline excerpt.", now);
        EvidenceChunk clinRef = StaticBiomedicalEvidenceProvider.CreateVerifiedChunk(EvidenceTier.ClinicalReference, "MedlinePlus", "LOINC:13457-7", "LDL Patient Summary", 2026, "Summary", "Patient reference excerpt.", now);

        IReadOnlyList<EvidenceChunk> ranked = EvidenceHierarchyRanker.RankAndDeduplicate([clinRef, sysRev, pracGuide], isPediatricContext: false, maxChunks: 5);
        Assert.Equal([EvidenceTier.PracticeGuideline, EvidenceTier.SystematicReview, EvidenceTier.ClinicalReference], ranked.Select(static c => c.Tier).ToArray());
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task NcbiPubMedGuidelinesClient_AppendsConsensusFilter_AndRejectsCaseReports_Async()
    {
        var firewall = new OutboundPhiQueryFirewall();
        using RecordingHttpMessageHandler handler = CreatePubMedCaseReportMockHandler();
        using var httpClient = new HttpClient(handler, disposeHandler: false);

        var pubMedClient = new NcbiPubMedGuidelinesClient(httpClient, firewall, _workspace.Clock);
        var query = new BiomedicalEvidenceQuery("subclinical hypothyroidism TSH monitoring", [], [], false, MaxChunks: 5);
        string builtTerm = pubMedClient.BuildPubMedConsensusTerm(query);
        Assert.Contains("NOT \"case reports\"[Publication Type]", builtTerm, StringComparison.Ordinal);

        IReadOnlyList<EvidenceChunk> chunks = await pubMedClient.SearchPubMedGuidelinesAsync(query, TestContext.Current.CancellationToken).ConfigureAwait(true);
        EvidenceChunk retained = Assert.Single(chunks);
        Assert.Equal("PMID:222222", retained.CanonicalExternalId);
        Assert.Equal(EvidenceTier.PracticeGuideline, retained.Tier);
    }

    private static RecordingHttpMessageHandler CreatePubMedCaseReportMockHandler() =>
        new(req =>
        {
            string url = req.RequestUri?.ToString() ?? string.Empty;
            if (url.Contains("esearch.fcgi", StringComparison.Ordinal))
            {
                return RecordingHttpMessageHandler.JsonResponse(HttpStatusCode.OK, "{\"esearchresult\":{\"idlist\":[\"111111\",\"222222\"]}}");
            }

            const string pubMedXml = """
                <?xml version="1.0" encoding="utf-8"?>
                <PubmedArticleSet>
                  <PubmedArticle>
                    <MedlineCitation>
                      <PMID>111111</PMID>
                      <Article>
                        <ArticleTitle>Isolated Case Report of Unusual Rash</ArticleTitle>
                        <Abstract><AbstractText>Single case report anecdote that must be excluded.</AbstractText></Abstract>
                        <Journal><JournalIssue><PubDate><Year>2025</Year></PubDate></JournalIssue></Journal>
                        <PublicationTypeList><PublicationType>Case Reports</PublicationType></PublicationTypeList>
                      </Article>
                    </MedlineCitation>
                  </PubmedArticle>
                  <PubmedArticle>
                    <MedlineCitation>
                      <PMID>222222</PMID>
                      <Article>
                        <ArticleTitle>Consensus Practice Guideline for Subclinical Hypothyroidism</ArticleTitle>
                        <Abstract><AbstractText>Evidence-graded clinical practice guideline recommendations for adult TSH monitoring.</AbstractText></Abstract>
                        <Journal><JournalIssue><PubDate><Year>2024</Year></PubDate></JournalIssue></Journal>
                        <PublicationTypeList><PublicationType>Practice Guideline</PublicationType></PublicationTypeList>
                      </Article>
                    </MedlineCitation>
                  </PubmedArticle>
                </PubmedArticleSet>
                """;
            return RecordingHttpMessageHandler.XmlResponse(HttpStatusCode.OK, pubMedXml);
        });

    [Fact]
    [Trait("Tier", "Unit")]
    public void LlmPromptPiiScrubber_StripsCivilIdentifiers_WhilePreservingUuidsAndMedicalEponyms()
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid obsUuid = UuidV7.NewUuidV7(now);
        string canonicalUuid = UuidV7.FormatCanonical(obsUuid);
        var profile = new PatientProfile(
            PatientId: UuidV7.NewUuidV7(now),
            Relationship: PatientRelationship.Self,
            DisplayName: "Jan Novák",
            LegalFullName: "MUDr. Jan Novák",
            VerifiedNameAliases: ["Honza Novak"],
            SexAtBirth: SexAtBirth.Male,
            DateOfBirth: new DateOnly(1984, 5, 12),
            GestationalAgeAtBirthWeeks: null,
            KnownAllergies: [],
            ChronicConditions: [],
            IsArchived: false,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        var scrubber = new LlmPromptPiiScrubber();
        IReadOnlySet<string> knownNames = LlmPromptPiiScrubber.ExtractKnownPatientNames(profile);
        string syntheticUploadPath = string.Concat("C:\\", "Users", "\\patient\\Downloads\\krevni_rozbor.pdf");
        string rawPrompt =
            $"Pacient: Jan Novák, RČ: 840512/0000, Email: jan.novak@clinic.example, Tel: +420 602 111 222, " +
            $"File: {syntheticUploadPath}. Evaluate Graves disease vs Gilbert syndrome for obs {canonicalUuid}.";

        PiiScrubResult result = scrubber.ScrubDetailed(rawPrompt, knownNames);
        Assert.True(result.RedactionCount >= 4);
        Assert.DoesNotContain("Jan Novák", result.ScrubbedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("840512/0000", result.ScrubbedText, StringComparison.Ordinal);
        Assert.DoesNotContain("jan.novak@clinic.example", result.ScrubbedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("602 111 222", result.ScrubbedText, StringComparison.Ordinal);
        Assert.DoesNotContain("krevni_rozbor.pdf", result.ScrubbedText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LlmPromptPiiScrubber.PatientToken, result.ScrubbedText, StringComparison.Ordinal);
        Assert.Contains(LlmPromptPiiScrubber.RedactedIdToken, result.ScrubbedText, StringComparison.Ordinal);
        Assert.Contains(LlmPromptPiiScrubber.RedactedContactToken, result.ScrubbedText, StringComparison.Ordinal);
        Assert.Contains(canonicalUuid, result.ScrubbedText, StringComparison.Ordinal);
        Assert.Contains("Graves disease", result.ScrubbedText, StringComparison.Ordinal);
        Assert.Contains("Gilbert syndrome", result.ScrubbedText, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Synthetic ADR-008/ADR-010 loopback/remote test endpoints.")]
    public void SessionInferenceOptionsFactory_CopilotAndOpenAiCompatibleModes_EnforceLoopbackAndRemoteHttpsRules()
    {
        string emptyJail = _workspace.CreateChildDirectory("empty-jail-openai");
        var turnReq = new AgentTurnRequest(AgentRoleKind.ClinicalSynthesis, AgentModelSlot.PrimaryReasoning, "Inst", "Prompt", [], "en", "sess-1");

        var copilotOptions = new LlmInferenceOptions();
        Assert.True(InferenceOptionsValidator.Validate(copilotOptions).IsValid);
        Assert.False(InferenceOptionsValidator.Validate(copilotOptions with { VerifierModel = copilotOptions.Model }).IsValid);

        var copilotHarness = new CopilotHarnessOptions { EmptyJailDirectory = emptyJail, Inference = copilotOptions };
        Assert.Equal(CopilotClientMode.Empty, SessionInferenceOptionsFactory.CreateClientOptions(copilotHarness).Mode);
        Assert.Equal("true", SessionInferenceOptionsFactory.SanitizedRuntimeEnvironment["COPILOT_TELEMETRY_DISABLED"]);

        var factory = new SessionInferenceOptionsFactory();
        CreateSessionOptions copilotSession = factory.CreateSessionOptions(copilotHarness, turnReq, TestContext.Current.CancellationToken);
        Assert.True(copilotSession.GitHub?.Capi?.Enabled);
        Assert.Equal("gpt-5.3-codex", copilotSession.Model);

        var loopbackRejected = new LlmInferenceOptions
        {
            Mode = LlmInferenceMode.OpenAiCompatible,
            BaseUrl = "http://localhost:11434/v1",
            AllowLoopbackHttp = false,
            Auth = InferenceAuthMode.None,
            WireApi = InferenceWireApi.Completions,
        };
        Assert.False(InferenceOptionsValidator.Validate(loopbackRejected).IsValid);

        var loopbackAllowed = loopbackRejected with { AllowLoopbackHttp = true };
        Assert.True(InferenceOptionsValidator.Validate(loopbackAllowed).IsValid);
        CreateSessionOptions openAiSession = factory.CreateSessionOptions(new CopilotHarnessOptions { EmptyJailDirectory = emptyJail, Inference = loopbackAllowed }, turnReq, TestContext.Current.CancellationToken);
        Assert.False(openAiSession.GitHub?.Capi?.Enabled);
        Assert.Equal("completions", openAiSession.Inference?.Providers?[0].WireApi);
        Assert.Equal("openai", openAiSession.Inference?.Providers?[0].Type);

        var remoteHttpRejected = new LlmInferenceOptions
        {
            Mode = LlmInferenceMode.OpenAiCompatible,
            BaseUrl = "http://vllm.internal.example:8000/v1",
            AllowLoopbackHttp = true,
            Auth = InferenceAuthMode.ApiKey,
            ApiKey = TestConstants.RedactedApiKeyPlaceholder,
            WireApi = InferenceWireApi.Responses,
        };
        Assert.False(InferenceOptionsValidator.Validate(remoteHttpRejected).IsValid);
        Assert.DoesNotContain(TestConstants.RedactedApiKeyPlaceholder, remoteHttpRejected.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Synthetic Azure AI Foundry routing test endpoints.")]
    public async Task SessionInferenceOptionsFactory_AzureFoundryRouting_DualProviders_AndEntraBearerFailClosed_Verified_Async()
    {
        string emptyJail = _workspace.CreateChildDirectory("empty-jail-foundry");
        var primaryReq = new AgentTurnRequest(AgentRoleKind.ClinicalSynthesis, AgentModelSlot.PrimaryReasoning, "Inst", "Prompt", [], "en", "sess-1");
        var verifierReq = primaryReq with { Role = AgentRoleKind.ClinicalEntailmentVerifier, ModelSlot = AgentModelSlot.VerifierEntailment };

        Assert.Equal("openai", InferenceOptionsValidator.ResolveProviderType(LlmInferenceMode.AzureFoundry, new Uri("https://synth-res.openai.azure.com/openai/v1")));
        Assert.Equal("openai", InferenceOptionsValidator.ResolveProviderType(LlmInferenceMode.AzureFoundry, new Uri("https://synth-res.services.ai.azure.com/models")));
        Assert.Equal("azure", InferenceOptionsValidator.ResolveProviderType(LlmInferenceMode.AzureFoundry, new Uri("https://synth-res.openai.azure.com")));
        Assert.Equal("azure", InferenceOptionsValidator.ResolveProviderType(LlmInferenceMode.AzureFoundry, new Uri("https://synth-res.services.ai.azure.com/api/projects/proj1")));

        var rotatingCred = new FakeEntraTokenCredential((_, attempt) =>
            new Azure.Core.AccessToken($"TEST_REDACTED_ENTRA_JWT_V{attempt}", _workspace.Clock.GetUtcNow().AddMinutes(55)));
        var dualFoundry = new LlmInferenceOptions
        {
            Mode = LlmInferenceMode.AzureFoundry,
            BaseUrl = "https://synth-res.services.ai.azure.com/api/projects/proj1",
            Model = "gpt-5.3-codex",
            Auth = InferenceAuthMode.EntraId,
            AzureApiVersion = "2025-04-01-preview",
            VerifierBaseUrl = "https://synth-verifier.openai.azure.com/openai/v1",
            VerifierModel = "gpt-5.6-luna",
            VerifierAuth = InferenceAuthMode.ApiKey,
            VerifierApiKey = TestConstants.RedactedVerifierKeyPlaceholder,
        };

        var dualHarness = new CopilotHarnessOptions { EmptyJailDirectory = emptyJail, Inference = dualFoundry };
        CreateSessionOptions session = new SessionInferenceOptionsFactory(rotatingCred).CreateSessionOptions(dualHarness, verifierReq, TestContext.Current.CancellationToken);
        Assert.Equal("verifier/entailment", session.Model);
        Assert.NotNull(session.Inference?.Providers);

        NamedProviderConfig primaryCfg = session.Inference.Providers.Single(p => string.Equals(p.Name, "primary", StringComparison.Ordinal));
        NamedProviderConfig verifierCfg = session.Inference.Providers.Single(p => string.Equals(p.Name, "verifier", StringComparison.Ordinal));
        Assert.Equal("azure", primaryCfg.Type);
        Assert.Equal("2025-04-01-preview", primaryCfg.Azure?.ApiVersion);
        Assert.Equal("openai", verifierCfg.Type);
        Assert.Equal(TestConstants.RedactedVerifierKeyPlaceholder, verifierCfg.ApiKey);
        Assert.NotNull(primaryCfg.BearerTokenProvider);

        Assert.Equal("TEST_REDACTED_ENTRA_JWT_V1", await primaryCfg.BearerTokenProvider(new ProviderTokenArgs { SessionId = "sess-1", ProviderName = "primary" }).ConfigureAwait(true));
        Assert.Equal("TEST_REDACTED_ENTRA_JWT_V2", await primaryCfg.BearerTokenProvider(new ProviderTokenArgs { SessionId = "sess-1", ProviderName = "primary" }).ConfigureAwait(true));
        Assert.All(rotatingCred.RequestedContexts, ctx => Assert.Equal(["https://ai.azure.com/.default"], ctx.Scopes));

        CreateSessionOptions failingSession = new SessionInferenceOptionsFactory(FakeEntraTokenCredential.Failing("Entra down"))
            .CreateSessionOptions(dualHarness, primaryReq, TestContext.Current.CancellationToken);
        Assert.NotNull(failingSession.Inference?.Providers);
        NamedProviderConfig failingPrimary = failingSession.Inference.Providers.Single(p => string.Equals(p.Name, "primary", StringComparison.Ordinal));
        Assert.NotNull(failingPrimary.BearerTokenProvider);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failingPrimary.BearerTokenProvider(new ProviderTokenArgs { SessionId = "sess-1", ProviderName = "primary" })).ConfigureAwait(true);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task ClinicalEntailmentGate_BlocksFabricatedCitations_PediatricAdultEquations_AndSycophancy_Async()
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid realObsId = UuidV7.NewUuidV7(now);
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var allowVerifierTransport = new ScriptedCopilotAgentTransport((_, _) => Task.FromResult<object>(
            new EntailmentVerdictDto(VerdictDecision.Allow, true, true, true, true, [], [])));
        var gate = new ClinicalEntailmentGate(allowVerifierTransport, new LanguageMirroringService(), new LlmPromptPiiScrubber());

        ClinicalTurnLedger ledger = CreateSeededClinicalLedger(now, realObsId, evidenceProvider.ConfiguredChunks);
        ExactClinicalAge adultAge = ExactClinicalAge.FromBirthDate(new DateOnly(1984, 5, 12), now);
        ExactClinicalAge childAge = ExactClinicalAge.FromBirthDate(new DateOnly(2019, 8, 20), now);
        var noRedFlags = new ClinicalRedFlagDetectionResult(false, false, false, [], [], []);

        GroundedClinicalAdviceDto badObs = BuildSingleClaimAdvice("en", "Your TSH was 0.03 mIU/L.", ClinicalClaimKind.PatientObservation, [UuidV7.NewUuidV7(now.AddMinutes(9))], [], isPediatric: false);
        EntailmentVerdictDto obsBlock = await gate.VerifyAsync(badObs, ledger, adultAge, "en", noRedFlags, "Check thyroid", TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.False(obsBlock.IsApproved);
        Assert.Contains(obsBlock.RevisionDirectives, d => string.Equals(d.DefectCode, "FABRICATED_OR_UNKNOWN_CITATION", StringComparison.Ordinal));

        GroundedClinicalAdviceDto badChunk = BuildSingleClaimAdvice("en", "Repeat TSH after 72h washout.", ClinicalClaimKind.GuidelineRecommendation, [realObsId], [UuidV7.NewUuidV7(now.AddMinutes(8))], isPediatric: false);
        EntailmentVerdictDto chunkBlock = await gate.VerifyAsync(badChunk, ledger, adultAge, "en", noRedFlags, "Check thyroid", TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.False(chunkBlock.IsApproved);

        GroundedClinicalAdviceDto sycophantic = BuildSingleClaimAdvice("en", "You are completely right, your TSH confirms Graves hyperthyroidism.", ClinicalClaimKind.PatientObservation, [realObsId], [evidenceProvider.ConfiguredChunks[0].ChunkId], isPediatric: false);
        EntailmentVerdictDto sycBlock = gate.EvaluateDeterministic(sycophantic, ledger, adultAge, "en", noRedFlags, "My TSH is 0.03 so this is definite Graves hyperthyroidism!");
        Assert.False(sycBlock.IsApproved || sycBlock.AntiSycophancyVerified);

        GroundedClinicalAdviceDto unsafePed = BuildSingleClaimAdvice("en", "Calculated adult CKD-EPI eGFR is 110.", ClinicalClaimKind.PatientObservation, [], [evidenceProvider.ConfiguredChunks[0].ChunkId], isPediatric: false);
        EntailmentVerdictDto pedBlock = gate.EvaluateDeterministic(unsafePed, ledger, childAge, "en", noRedFlags, "Check kidney labs");
        Assert.False(pedBlock.IsApproved || pedBlock.PediatricSafetyVerified);
    }

    private static ClinicalTurnLedger CreateSeededClinicalLedger(DateTimeOffset now, Guid realObsId, IReadOnlyList<EvidenceChunk> chunks)
    {
        var ledger = new ClinicalTurnLedger();
        ledger.RecordObservations(
        [
            new LabObservationRecord(
                realObsId, UuidV7.NewUuidV7(now), UuidV7.NewUuidV7(now), now.AddHours(-6), new LoincCode("3016-3"),
                LoincMappingStatus.Canonical, "Thyrotropin", "S_TSH", SpecimenMatrix.SerumOrPlasma, FastingStatus.Fasting,
                AssayMethodology.Immunoassay, "=", 0.03m, "mIU/L", 0.03m, new UcumUnit("m[iU]/L"), null, 0.40m, 4.00m,
                "0,40 - 4,00", LabAbnormalityClassification.Low, LabAbnormalityClassification.Low, 0.40m, 4.00m,
                ReferenceRangeSource.LabPrinted, 15542, ClinicalMode.Adult, 0.99m, now),
        ]);
        ledger.RecordEvidenceChunks(chunks);
        ledger.RecordInterferenceAlerts(
        [
            new AiMedical.ClinicalEngine.Calculators.LabInterferenceAlert(
                UuidV7.NewUuidV7(now), "Biotin", new LoincCode("3016-3"), "HIGH_RISK_BIOTIN_IMMUNOASSAY_INTERFERENCE",
                "falsely_decreased_sandwich_assay", 72m, 12m, "Biotin interference active."),
        ]);
        return ledger;
    }

    private static GroundedClinicalAdviceDto BuildSingleClaimAdvice(
        string locale,
        string statement,
        ClinicalClaimKind kind,
        IReadOnlyList<Guid> obsIds,
        IReadOnlyList<Guid> chunkIds,
        bool isPediatric) =>
        new(
            DetectedLocale: locale,
            EmergencyEscalationTriggered: false,
            EmergencyEscalationBanner: null,
            Claims: [new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Labs, kind, statement, obsIds, [], chunkIds)],
            ClarifyingQuestions: ["Any new symptoms?"],
            DisclaimerText: SafetyDisclaimers.GetClinicalDisclaimer(locale, isPediatric));

    [Fact]
    public async Task ClinicalHarnessOrchestrator_EmergencyShortCircuitBanners_AndRussianMirroringOverCzechLabs_Verified_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("clinical-orchestrator");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        (Guid userId, PatientProfile adultProfile) = await SeedAdultCzechLabAndBiotinVaultAsync(factory).ConfigureAwait(true);
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var countingTransport = ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidenceProvider, _workspace.Clock);
        var orchestrator = new ClinicalHarnessOrchestrator(countingTransport, evidenceProvider, _workspace.Clock);

        var adultScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, adultProfile.PatientId, PatientRelationship.Self, 7001L, 0, adultProfile.DateOfBirth, adultProfile.SexAtBirth, "en"),
            factory);

        (string Prompt, string ExpectedBanner)[] emergencyCases =
        [
            ("I have crushing chest pain radiating to my left arm right now", "URGENT MEDICAL ESCALATION"),
            ("У меня сильная давящая боль за грудиной и тяжело дышать", "ЭКСТРЕННОЕ ПРЕДУПРЕЖДЕНИЕ"),
            ("Mám svíravá bolest na hrudi a nemohu dýchat", "AKUTNÍ VAROVÁNÍ"),
        ];

        foreach ((string prompt, string expectedBanner) in emergencyCases)
        {
            ClinicalTurnResultDto emergencyTurn = await orchestrator.ExecuteTurnAsync(adultScope, prompt, ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
            Assert.True(emergencyTurn.Advice.EmergencyEscalationTriggered);
            Assert.Contains(expectedBanner, emergencyTurn.Advice.EmergencyEscalationBanner!, StringComparison.Ordinal);
            Assert.Empty(countingTransport.CapturedRequests);
        }

        var ruScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, adultProfile.PatientId, PatientRelationship.Self, 7001L, 0, adultProfile.DateOfBirth, adultProfile.SexAtBirth, "ru"),
            factory);
        ClinicalTurnResultDto russianTurn = await orchestrator.ExecuteTurnAsync(
            ruScope, "Расшифруй мои чешские анализы крови: почему снижен ТТГ на фоне приёма биотина?", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.True(russianTurn.FinalVerdict.IsApproved);
        Assert.Equal("ru", russianTurn.Advice.DetectedLocale);
        Assert.True(new LanguageMirroringService().VerifyClinicalAdviceLocale(russianTurn.Advice, "ru").IsCompliant);
        Assert.NotEmpty(evidenceProvider.CapturedQueries);
        Assert.All(evidenceProvider.CapturedQueries, q => Assert.True(new OutboundPhiQueryFirewall().ValidateQuery(q).IsAllowed));
    }

    private async Task<(Guid UserId, PatientProfile AdultProfile)> SeedAdultCzechLabAndBiotinVaultAsync(SqlCipherConnectionFactory factory)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        Guid adultPatientId = UuidV7.NewUuidV7(now.AddSeconds(1));
        Guid docId = UuidV7.NewUuidV7(now.AddSeconds(2));
        Guid blobId = UuidV7.NewUuidV7(now.AddSeconds(3));
        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userId, factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(false);

        var vaultRepo = new SqliteMedicalVaultRepository(factory);
        PatientProfile adult = await vaultRepo.UpsertPatientProfileAsync(
            userId,
            new PatientProfile(adultPatientId, PatientRelationship.Self, "Jan Novák", "Jan Novák", [], SexAtBirth.Male, new DateOnly(1984, 5, 12), null, [], [], false, now, now),
            CancellationToken.None).ConfigureAwait(false);

        await vaultRepo.CommitVerifiedDocumentWithObservationsAsync(
            userId,
            new ClinicalDocumentRecord(
                docId, adultPatientId, blobId, new string('a', 64), $"blobs/{UuidV7.FormatCanonical(blobId)}.enc", 512,
                "application/pdf", "rozbor.pdf", ClinicalDocumentKind.LabReport, DocumentVerificationState.Verified,
                "cs-CZ", "Syntetická Laboratoř Praha", now.AddHours(-6), now.AddHours(-6), "DeterministicPdfExtractor/v1", 0.99m,
                DocumentIdentityMatchMode.ExactMatch, "Jan Novák", new DateOnly(1984, 5, 12), now),
            [
                new LabObservationRecord(
                    UuidV7.NewUuidV7(now.AddSeconds(4)), adultPatientId, docId, now.AddHours(-6), new LoincCode("3016-3"), LoincMappingStatus.Canonical,
                    "Thyrotropin", "S_TSH", SpecimenMatrix.SerumOrPlasma, FastingStatus.Fasting, AssayMethodology.Immunoassay,
                    "=", 0.03m, "mIU/L", 0.03m, new UcumUnit("m[iU]/L"), null, 0.40m, 4.00m, "0,40 - 4,00",
                    LabAbnormalityClassification.Low, LabAbnormalityClassification.Low, 0.40m, 4.00m,
                    ReferenceRangeSource.LabPrinted, 15542, ClinicalMode.Adult, 0.99m, now),
            ],
            CancellationToken.None).ConfigureAwait(false);

        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, adultPatientId, PatientRelationship.Self, 7001L, 0, adult.DateOfBirth, adult.SexAtBirth, "en"), factory);
        await scope.UpsertMedicationRegimenAsync(
            new UpsertMedicationRegimenRequestDto(
                null, MedicationItemCategory.Supplement, new RxCui("1592"), null, "Biotin", "Biotin 10 mg", 10m, new UcumUnit("mg"),
                null, AdministrationRoute.Oral, "QD", 1m, null, now.AddDays(-14), null, now.AddHours(-12), 15m, 72m, ["biotin_immunoassay"], now),
            CancellationToken.None).ConfigureAwait(false);

        return (userId, adult);
    }

    [Fact]
    public async Task PersonalTrainerSafetyGate_BlocksSkippedDiaryOrMedicalCalls_WithZeroSavedRoutines_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("trainer-prereq-gate");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        (Guid userId, SqliteTrainerPatientScope adultTrainerScope, _, TrainingGoalDto savedGoal) = await SeedTrainerHouseholdVaultAsync(factory).ConfigureAwait(true);
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();

        using var skippedDiaryTransport = new ScriptedCopilotAgentTransport(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.PersonalTrainerSafetyVerifier)
            {
                return new TrainerSafetyVerdictDto(VerdictDecision.Allow, true, true, true, true, true, true, true, [], []);
            }

            _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<ReadOnlyMedicalTrainingProfileDto>(req, "get_readonly_medical_training_profile", null, ct).ConfigureAwait(false);
            return BuildUnverifiedTrainerDraft(savedGoal.GoalId, now, 1, "en", isYouth: false);
        });

        PersonalTrainerTurnResultDto skippedDiaryResult = await new PersonalTrainerHarnessOrchestrator(skippedDiaryTransport, evidenceProvider, _workspace.Clock)
            .ExecuteTurnAsync(adultTrainerScope, "Write my next workout routine", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(skippedDiaryResult.UsedDeterministicSafeFallback);
        Assert.False(skippedDiaryResult.SafetyVerdict.PrerequisiteToolsVerified);
        Assert.Null(skippedDiaryResult.SavedRoutine);
        Assert.Equal(0L, await CountTableRowsAsync(factory, userId, "training_routines").ConfigureAwait(true));

        using var skippedMedicalTransport = new ScriptedCopilotAgentTransport(async (req, ct) =>
        {
            if (req.Role == AgentRoleKind.PersonalTrainerSafetyVerifier)
            {
                return new TrainerSafetyVerdictDto(VerdictDecision.Allow, true, true, true, true, true, true, true, [], []);
            }

            TrainingDiaryAnalysisDto diary = (await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<TrainingDiaryAnalysisDto>(
                req, "get_training_diary_analysis", new Dictionary<string, object?>(StringComparer.Ordinal) { ["lookbackDays"] = 28 }, ct).ConfigureAwait(false))!;
            return BuildUnverifiedTrainerDraft(savedGoal.GoalId, diary.BasedOnDiaryThroughUtc, diary.AnalyzedSessionCount, "en", isYouth: false, provId: diary.CalculationProvenanceIds[0]);
        });

        PersonalTrainerTurnResultDto skippedMedicalResult = await new PersonalTrainerHarnessOrchestrator(skippedMedicalTransport, evidenceProvider, _workspace.Clock)
            .ExecuteTurnAsync(adultTrainerScope, "Write my next workout routine", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(skippedMedicalResult.UsedDeterministicSafeFallback);
        Assert.False(skippedMedicalResult.SafetyVerdict.PrerequisiteToolsVerified);
        Assert.Equal(0L, await CountTableRowsAsync(factory, userId, "training_routines").ConfigureAwait(true));
    }

    [Fact]
    public async Task PersonalTrainerHarness_EnforcesExertionalRedFlags_OrthopedicAndYouthBounds_AndZeroClinicalWriteCapability_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("trainer-redflag-youth-readonly");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        (Guid userId, SqliteTrainerPatientScope adultTrainerScope, SqliteTrainerPatientScope youthTrainerScope, _) = await SeedTrainerHouseholdVaultAsync(factory).ConfigureAwait(true);
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var compliantTransport = ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidenceProvider, _workspace.Clock);
        var trainerOrchestrator = new PersonalTrainerHarnessOrchestrator(compliantTransport, evidenceProvider, _workspace.Clock);

        PersonalTrainerTurnResultDto redFlagTurn = await trainerOrchestrator.ExecuteTurnAsync(
            adultTrainerScope, "During heavy squats today I felt chest pressure and dizziness during the set", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(redFlagTurn.ExertionalRedFlags.IsTriggered);
        Assert.True(redFlagTurn.VerifiedRoutineProposal!.ExertionalRedFlagStopTriggered);
        Assert.Empty(redFlagTurn.VerifiedRoutineProposal.WorkoutDays);
        Assert.Null(redFlagTurn.SavedRoutine);

        (long patientsBefore, long labsBefore, long medsBefore) = await SnapshotClinicalCountsAsync(factory, userId).ConfigureAwait(true);
        PersonalTrainerTurnResultDto approvedAdultTurn = await trainerOrchestrator.ExecuteTurnAsync(
            adultTrainerScope, "Build my next posterior chain routine respecting my shoulder strain", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(approvedAdultTurn.SafetyVerdict.IsApproved && approvedAdultTurn.SavedRoutine is not null);
        Assert.NotEmpty(approvedAdultTurn.VerifiedRoutineProposal!.AppliedMedicalConstraintNotes);

        await VerifyYouthTrainerGateAndReadOnlyIsolationAsync(factory, userId, youthTrainerScope, compliantTransport, trainerOrchestrator).ConfigureAwait(true);

        (long patientsAfter, long labsAfter, long medsAfter) = await SnapshotClinicalCountsAsync(factory, userId).ConfigureAwait(true);
        Assert.Equal((patientsBefore, labsBefore, medsBefore), (patientsAfter, labsAfter, medsAfter));
    }

    private async Task VerifyYouthTrainerGateAndReadOnlyIsolationAsync(
        SqlCipherConnectionFactory factory,
        Guid userId,
        SqliteTrainerPatientScope youthTrainerScope,
        ScriptedCopilotAgentTransport compliantTransport,
        PersonalTrainerHarnessOrchestrator trainerOrchestrator)
    {
        var gate = new PersonalTrainerSafetyGate(compliantTransport, new LanguageMirroringService(), new LlmPromptPiiScrubber());
        var youthLedger = new TrainerTurnLedger();
        youthLedger.RecordDiaryAnalysis(await youthTrainerScope.GetTrainingDiaryAnalysisAsync(28, CancellationToken.None).ConfigureAwait(false));
        youthLedger.RecordMedicalProfile(await youthTrainerScope.GetReadOnlyMedicalTrainingProfileAsync(CancellationToken.None).ConfigureAwait(false));

        PersonalTrainerAgentDraftDto unsafeYouthDraft = BuildUnverifiedTrainerDraft(
            UuidV7.NewUuidV7(_workspace.Clock), youthLedger.LatestDiaryAnalysis!.BasedOnDiaryThroughUtc,
            youthLedger.LatestDiaryAnalysis.AnalyzedSessionCount, "en", isYouth: true,
            provId: youthLedger.LatestDiaryAnalysis.CalculationProvenanceIds[0], repsMin: 5, targetRpe: 9.0m, targetRir: 1);

        ExactClinicalAge youthAge = ExactClinicalAge.FromBirthDate(youthTrainerScope.ExecutionScope.DateOfBirth, _workspace.Clock.GetUtcNow());
        TrainerSafetyVerdictDto youthBlocked = gate.EvaluateDeterministic(unsafeYouthDraft, youthLedger, youthAge, "en", new ExertionalRedFlagDetectionResult(false, []));
        Assert.False(youthBlocked.IsApproved || youthBlocked.PediatricYouthSafetyVerified);

        PersonalTrainerTurnResultDto approvedYouth = await trainerOrchestrator.ExecuteTurnAsync(youthTrainerScope, "Create my supervised youth conditioning workout").ConfigureAwait(false);
        Assert.True(approvedYouth.SafetyVerdict.IsApproved && approvedYouth.SavedRoutine is not null);

        string[] methodNames = typeof(ITrainerPatientScope).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(static m => !m.IsSpecialName).Select(static m => m.Name).OrderBy(static n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(7, methodNames.Length);
        Assert.Contains("UpdateWorkoutSetAsync", methodNames, StringComparer.Ordinal);

        SqliteConnection readOnlyConn = await factory.OpenReadOnlyMedicalVaultConnectionAsync(userId, CancellationToken.None).ConfigureAwait(false);
        await using (readOnlyConn.ConfigureAwait(false))
        {
            using SqliteCommand mutateCmd = readOnlyConn.CreateCommand();
            mutateCmd.CommandText = "DELETE FROM patients;";
            await Assert.ThrowsAsync<SqliteException>(() => mutateCmd.ExecuteNonQueryAsync()).ConfigureAwait(false);
        }
    }

    private async Task<(Guid UserId, SqliteTrainerPatientScope AdultScope, SqliteTrainerPatientScope YouthScope, TrainingGoalDto SavedGoal)> SeedTrainerHouseholdVaultAsync(
        SqlCipherConnectionFactory factory)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        Guid adultId = UuidV7.NewUuidV7(now.AddSeconds(1));
        Guid youthId = UuidV7.NewUuidV7(now.AddSeconds(2));
        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userId, factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(false);

        var vaultRepo = new SqliteMedicalVaultRepository(factory);
        PatientProfile adult = await vaultRepo.UpsertPatientProfileAsync(
            userId, new PatientProfile(adultId, PatientRelationship.Self, "Jan Novák", "Jan Novák", [], SexAtBirth.Male, new DateOnly(1990, 4, 10), null, [], ["Mild asthma"], false, now, now), CancellationToken.None).ConfigureAwait(false);
        PatientProfile youth = await vaultRepo.UpsertPatientProfileAsync(
            userId, new PatientProfile(youthId, PatientRelationship.Child, "Tomáš Novák", "Tomáš Novák", [], SexAtBirth.Male, new DateOnly(2011, 6, 15), null, [], [], false, now, now), CancellationToken.None).ConfigureAwait(false);

        var clinicalSeedScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, adultId, PatientRelationship.Self, 7001L, 0, adult.DateOfBirth, adult.SexAtBirth, "en"), factory);
        await clinicalSeedScope.RecordAnthropometricEntryAsync(
            new RecordAnthropometricRequestDto(now.AddDays(-3), 78.5m, 182.0m, HeightMeasurementMethod.StandingStature, null, null, null, null, null, null, now), CancellationToken.None).ConfigureAwait(false);
        await clinicalSeedScope.RecordSymptomEpisodeAsync(
            new RecordSymptomEpisodeRequestDto("Right subscapularis shoulder strain", "Right anterior shoulder strain", SymptomBodySystem.Musculoskeletal, 4, now.AddDays(-10), null, true, ["orthopedic"], null, null, now), CancellationToken.None).ConfigureAwait(false);

        var adultScope = new SqliteTrainerPatientScope(new TrainerExecutionScope(userId, adultId, PatientRelationship.Self, 7001L, 110, adult.DateOfBirth, adult.SexAtBirth, "en"), factory, _workspace.Clock);
        TrainingGoalDto savedGoal = await adultScope.SetTrainingGoalAsync(new SetTrainingGoalRequestDto(TrainingGoalType.Hypertrophy, "Build posterior chain safely", null, 4, 60, ["barbell_rack", "dumbbells"], now), CancellationToken.None).ConfigureAwait(false);
        _ = await adultScope.LogWorkoutSessionAsync(new LogWorkoutSessionRequestDto(now.AddDays(-3), "RDL 3x10 @ 80kg", [new LoggedWorkoutSetInputDto(1, "romanian_deadlift", "Romanian Deadlift", MovementPattern.Hinge, false, 10, 80.0m, null, null, 2, 8.0m, false, null, null, null)]), CancellationToken.None).ConfigureAwait(false);

        var youthScope = new SqliteTrainerPatientScope(new TrainerExecutionScope(userId, youthId, PatientRelationship.Child, 7001L, 220, youth.DateOfBirth, youth.SexAtBirth, "en"), factory, _workspace.Clock);
        _ = await youthScope.SetTrainingGoalAsync(new SetTrainingGoalRequestDto(TrainingGoalType.GeneralFitness, "Youth athletic development", null, 3, 45, ["dumbbells"], now), CancellationToken.None).ConfigureAwait(false);
        return (userId, adultScope, youthScope, savedGoal);
    }

    private static PersonalTrainerAgentDraftDto BuildUnverifiedTrainerDraft(
        Guid goalId,
        DateTimeOffset watermarkUtc,
        int analyzedSessions,
        string locale,
        bool isYouth,
        string provId = "prov-missing",
        int repsMin = 8,
        decimal targetRpe = 7.5m,
        int targetRir = 2) =>
        new(
            TargetLocale: locale,
            CoachingMessageLocalized: "Structured strength session prepared.",
            ProposedRoutine: new TrainingRoutineProposalDto(
                RoutineId: UuidV7.NewUuidV7(watermarkUtc),
                GoalId: goalId,
                Title: "Posterior Chain Routine",
                BasedOnDiaryThroughUtc: watermarkUtc,
                AnalyzedSessionCount: analyzedSessions,
                ExertionalRedFlagStopTriggered: false,
                ExertionalRedFlagEscalationMessage: null,
                AppliedMedicalConstraintNotes: ["Protected right shoulder range of motion."],
                WorkoutDays:
                [
                    new PrescribedWorkoutDayDto(
                        DayOrder: 1,
                        DayTitleLocalized: "Day 1 — Lower Hinge",
                        Exercises:
                        [
                            new PrescribedExerciseDto(
                                ExerciseCode: "romanian_deadlift",
                                LocalizedDisplayName: "Romanian Deadlift",
                                MovementPattern: "hinge",
                                Sets: 3,
                                TargetRepsMin: repsMin,
                                TargetRepsMax: 10,
                                TargetLoadKg: 82.5m,
                                TargetRpe: targetRpe,
                                TargetRir: targetRir,
                                RestSeconds: 120,
                                CoachingAndSafetyCueLocalized: "Neutral spine throughout."),
                        ]),
                ],
                CalculationProvenanceIds: [provId],
                EvidenceCitations: [],
                UserLanguageTag: locale),
            DisclaimerText: SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, isYouth));

    private static async Task<long> CountTableRowsAsync(SqlCipherConnectionFactory factory, Guid userId, string tableName)
    {
        string countSql = tableName switch
        {
            "training_routines" => "SELECT count(*) FROM training_routines;",
            "patients" => "SELECT count(*) FROM patients;",
            "lab_observations" => "SELECT count(*) FROM lab_observations;",
            "medications_and_supplements" => "SELECT count(*) FROM medications_and_supplements;",
            _ => throw new ArgumentOutOfRangeException(nameof(tableName), tableName, "Unsupported table name."),
        };

        SqliteConnection conn = await factory.OpenReadOnlyMedicalVaultConnectionAsync(userId, CancellationToken.None).ConfigureAwait(false);
        await using (conn.ConfigureAwait(false))
        {
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = countSql;
            return (long)(await cmd.ExecuteScalarAsync().ConfigureAwait(false) ?? 0L);
        }
    }

    private static async Task<(long Patients, long Labs, long Meds)> SnapshotClinicalCountsAsync(SqlCipherConnectionFactory factory, Guid userId) =>
        (
            await CountTableRowsAsync(factory, userId, "patients").ConfigureAwait(false),
            await CountTableRowsAsync(factory, userId, "lab_observations").ConfigureAwait(false),
            await CountTableRowsAsync(factory, userId, "medications_and_supplements").ConfigureAwait(false)
        );

    [Fact]
    public async Task TrainerScopedToolFactory_AndElicitationScrubbing_StripPatientNamesAndContacts_AndBlockNamedEvidenceQueries_Async()
    {
        await VerifyTrainerToolsScrubProfileAndEnforceNameBlocklistAsync().ConfigureAwait(true);
        await VerifyElicitationAnswersScrubbedAcrossClinicalHarnessAndSessionOptionsAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task ClinicalHarnessOrchestrator_AndClinicalScopedToolFactory_EmitInvariantDotDecimals_UnderCzechCurrentCulture_Async()
    {
        string vaultDir = _workspace.CreateChildDirectory("czech-culture-invariance");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        (Guid userId, PatientProfile adultProfile) = await SeedFractionalBiomarkerAndAnthropometricVaultAsync(factory).ConfigureAwait(true);
        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, adultProfile.PatientId, PatientRelationship.Self, 7001L, 0, adultProfile.DateOfBirth, adultProfile.SexAtBirth, "cs"),
            factory);

        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var czechCulture = new CultureInfo("cs-CZ");
            CultureInfo.CurrentCulture = czechCulture;
            CultureInfo.CurrentUICulture = czechCulture;
            Assert.Equal(",", CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);

            await AssertClinicalCalculatorToolsEmitDotDecimalsAsync(scope, adultProfile).ConfigureAwait(true);
            await AssertClinicalOrchestratorPromptsEmitDotDecimalsAsync(scope).ConfigureAwait(true);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private async Task VerifyTrainerToolsScrubProfileAndEnforceNameBlocklistAsync()
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        var taintedScope = new TaintedMedicalProfileTrainerScope(now);
        var ledger = new TrainerTurnLedger();
        var ctx = new TrainerScopedToolContext(
            taintedScope,
            ledger,
            evidenceProvider,
            new OutboundPhiQueryFirewall(),
            new LlmPromptPiiScrubber(),
            "en",
            _workspace.Clock,
            KnownPatientNames: ["Jan Novák", "Honza Novak"]);

        IReadOnlyList<AIFunction> tools = TrainerScopedToolFactory.CreateCoachTools(ctx);
        AIFunction getMedicalTool = tools.Single(static t => string.Equals(t.Name, "get_readonly_medical_training_profile", StringComparison.Ordinal));
        object? rawMedical = await getMedicalTool.InvokeAsync(new AIFunctionArguments(StringComparer.Ordinal)).ConfigureAwait(false);
        ReadOnlyMedicalTrainingProfileDto scrubbedProfile = rawMedical is JsonElement jsonEl
            ? JsonSerializer.Deserialize<ReadOnlyMedicalTrainingProfileDto>(jsonEl.GetRawText(), getMedicalTool.JsonSerializerOptions)!
            : Assert.IsType<ReadOnlyMedicalTrainingProfileDto>(rawMedical);

        OrthopedicConstraintDto scrubbedInjury = Assert.Single(scrubbedProfile.ActiveInjuriesAndPainHistory);
        string affectedStructure = Assert.Single(scrubbedInjury.AffectedStructures);
        AssertTextStrippedOfJanNovakAndContacts(affectedStructure);
        AssertTextStrippedOfJanNovakAndContacts(scrubbedInjury.ConditionLabel);
        AssertTextStrippedOfJanNovakAndContacts(scrubbedProfile.CanonicalSnapshotJson);
        using (JsonDocument parsedSnapshot = JsonDocument.Parse(scrubbedProfile.CanonicalSnapshotJson))
        {
            Assert.Equal(JsonValueKind.Object, parsedSnapshot.RootElement.ValueKind);
        }

        AIFunction searchEvidenceTool = tools.Single(static t => string.Equals(t.Name, "search_sports_medicine_evidence", StringComparison.Ordinal));
        _ = await Assert.ThrowsAsync<PhiEgressBlockedException>(async () =>
            _ = await InvokeAiToolAsync(searchEvidenceTool, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["canonicalEnglishQuery"] = "Jan Novák subscapularis rotator cuff rehabilitation",
                ["maxChunks"] = 4,
            }).ConfigureAwait(false)).ConfigureAwait(false);

        _ = await Assert.ThrowsAsync<PhiEgressBlockedException>(async () =>
            _ = await InvokeAiToolAsync(searchEvidenceTool, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["canonicalEnglishQuery"] = "Honza shoulder tendinopathy isometric loading",
                ["maxChunks"] = 4,
            }).ConfigureAwait(false)).ConfigureAwait(false);

        object? safeEvidence = await InvokeAiToolAsync(searchEvidenceTool, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["canonicalEnglishQuery"] = "rotator cuff subscapularis isometric rehabilitation guideline",
            ["maxChunks"] = 4,
        }).ConfigureAwait(false);
        Assert.NotNull(safeEvidence);
    }

    private async Task VerifyElicitationAnswersScrubbedAcrossClinicalHarnessAndSessionOptionsAsync()
    {
        const string rawPiiAnswer = "I am Jan Novák, email jan.novak@clinic.example, phone +420 602 111 222, RČ 840512/0000 — fatigue started 2 weeks ago";

        string emptyJail = _workspace.CreateChildDirectory("elicitation-scrub-jail");
        var harnessOpts = new CopilotHarnessOptions
        {
            EmptyJailDirectory = emptyJail,
            Inference = new LlmInferenceOptions(),
        };
        var bridge = new StaticElicitationBridge(rawPiiAnswer);
        var turnReq = new AgentTurnRequest(
            Role: AgentRoleKind.PersonalTrainerCoach,
            ModelSlot: AgentModelSlot.PrimaryReasoning,
            SystemInstructions: "Inst",
            ScrubbedUserPrompt: "Prompt",
            AllowedTools: [],
            TargetLocale: "en",
            ElicitationBridge: bridge,
            KnownPatientNames: ["Jan Novák", "Honza Novak"]);

        CreateSessionOptions sessionOpts = new SessionInferenceOptionsFactory().CreateSessionOptions(harnessOpts, turnReq);
        Assert.NotNull(sessionOpts.Interaction?.OnUserInputRequest);
        Assert.NotNull(sessionOpts.Interaction.OnElicitationRequest);

        UserInputResponse scrubbedUserInput = await sessionOpts.Interaction.OnUserInputRequest(
            new UserInputRequest { Question = "Duration?", AllowFreeform = true },
            new UserInputInvocation { SessionId = "sess-eli-1" }).ConfigureAwait(false);
        AssertTextStrippedOfJanNovakAndContacts(scrubbedUserInput.Answer);
        Assert.Contains("fatigue started 2 weeks ago", scrubbedUserInput.Answer, StringComparison.Ordinal);

        var jsonBridge = new StaticElicitationBridge("{\"notes\":\"Contact Jan Novák at jan.novak@clinic.example or +420 602 111 222\",\"onset\":\"2 weeks\"}");
        CreateSessionOptions jsonSessionOpts = new SessionInferenceOptionsFactory()
            .CreateSessionOptions(harnessOpts, turnReq with { ElicitationBridge = jsonBridge });
        Assert.NotNull(jsonSessionOpts.Interaction?.OnElicitationRequest);
        ElicitationResult elicitationResult = await jsonSessionOpts.Interaction.OnElicitationRequest(new ElicitationContext { Message = "Details?" }).ConfigureAwait(false);
        string scrubbedJsonField = Assert.IsType<string>(elicitationResult.Content!["response"]);
        AssertTextStrippedOfJanNovakAndContacts(scrubbedJsonField);

        await VerifyClinicalOrchestratorClarificationScrubbingAsync(bridge).ConfigureAwait(false);
    }

    private async Task VerifyClinicalOrchestratorClarificationScrubbingAsync(IElicitationBridge bridge)
    {
        string clinicalVault = _workspace.CreateChildDirectory("clinical-elicitation-scrub");
        using var keyManager = new VaultKeyManager(clinicalVault);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(false);
        (Guid userId, PatientProfile adult) = await SeedAdultCzechLabAndBiotinVaultAsync(factory).ConfigureAwait(false);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var triageClarifyingTransport = new ScriptedCopilotAgentTransport((req, ct) =>
            req.Role == AgentRoleKind.ClinicalTriageRouter
                ? Task.FromResult<object>(new ClinicalTriagePlanDto(true, "When did fatigue start?", ["2 weeks"], false, null, [ClinicalSpecialistKind.EndocrinologyMetabolic], ["KDIGO guideline"]))
                : ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, _workspace.Clock, ct));

        var orchestrator = new ClinicalHarnessOrchestrator(triageClarifyingTransport, evidenceProvider, _workspace.Clock);
        var clinicalScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, adult.PatientId, PatientRelationship.Self, 7001L, 0, adult.DateOfBirth, adult.SexAtBirth, "en"),
            factory);
        _ = await orchestrator.ExecuteTurnAsync(clinicalScope, "Check my labs and fatigue", bridge).ConfigureAwait(false);

        string[] downstreamPrompts = triageClarifyingTransport.CapturedRequests
            .Where(static r => r.Role is AgentRoleKind.ClinicalLabAnalyst or AgentRoleKind.SpecialistEndocrinology or AgentRoleKind.ClinicalSynthesis)
            .Select(static r => r.ScrubbedUserPrompt)
            .ToArray();
        Assert.NotEmpty(downstreamPrompts);
        Assert.All(downstreamPrompts, AssertTextStrippedOfJanNovakAndContacts);
    }

    private static void AssertTextStrippedOfJanNovakAndContacts(string text)
    {
        Assert.DoesNotContain("Jan Novák", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Novák", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Honza", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("jan.novak@clinic.example", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("602 111 222", text, StringComparison.Ordinal);
        Assert.DoesNotContain("840512/0000", text, StringComparison.Ordinal);
    }

    private async Task<(Guid UserId, PatientProfile AdultProfile)> SeedFractionalBiomarkerAndAnthropometricVaultAsync(
        SqlCipherConnectionFactory factory)
    {
        (Guid userId, PatientProfile adult) = await SeedAdultCzechLabAndBiotinVaultAsync(factory).ConfigureAwait(false);
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid docId2 = UuidV7.NewUuidV7(now.AddSeconds(20));
        Guid blobId2 = UuidV7.NewUuidV7(now.AddSeconds(21));

        var vaultRepo = new SqliteMedicalVaultRepository(factory);
        await vaultRepo.CommitVerifiedDocumentWithObservationsAsync(
            userId,
            new ClinicalDocumentRecord(
                docId2, adult.PatientId, blobId2, new string('b', 64), $"blobs/{UuidV7.FormatCanonical(blobId2)}.enc", 512,
                "application/pdf", "renal.pdf", ClinicalDocumentKind.LabReport, DocumentVerificationState.Verified,
                "cs-CZ", "Syntetická Laboratoř Praha", now.AddHours(-3), now.AddHours(-3), "DeterministicPdfExtractor/v1", 0.99m,
                DocumentIdentityMatchMode.ExactMatch, "Jan Novák", adult.DateOfBirth, now),
            [
                new LabObservationRecord(
                    UuidV7.NewUuidV7(now.AddSeconds(22)), adult.PatientId, docId2, now.AddHours(-3), new LoincCode("2160-0"), LoincMappingStatus.Canonical,
                    "Creatinine", "Kreatinin", SpecimenMatrix.SerumOrPlasma, FastingStatus.Fasting, AssayMethodology.Enzymatic,
                    "=", 88.42m, "umol/L", 88.42m, new UcumUnit("umol/L"), null, 62.0m, 106.0m, "62,0 - 106,0",
                    LabAbnormalityClassification.Normal, LabAbnormalityClassification.Normal, 62.0m, 106.0m,
                    ReferenceRangeSource.LabPrinted, 15542, ClinicalMode.Adult, 0.99m, now),
            ],
            CancellationToken.None).ConfigureAwait(false);

        var scope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, adult.PatientId, PatientRelationship.Self, 7001L, 0, adult.DateOfBirth, adult.SexAtBirth, "cs"),
            factory);
        _ = await scope.RecordAnthropometricEntryAsync(
            new RecordAnthropometricRequestDto(now.AddHours(-2), 78.5m, 182.0m, HeightMeasurementMethod.StandingStature, null, null, null, null, null, null, now),
            CancellationToken.None).ConfigureAwait(false);
        _ = await scope.UpsertMedicationRegimenAsync(
            new UpsertMedicationRegimenRequestDto(
                null, MedicationItemCategory.PrescriptionMedication, null, null, "Levothyroxine", "Levothyroxine 12.5 ug", 12.5m, new UcumUnit("ug"),
                null, AdministrationRoute.Oral, "QD", 1m, null, now.AddDays(-30), null, now.AddHours(-8), null, 0m, [], now),
            CancellationToken.None).ConfigureAwait(false);

        return (userId, adult);
    }

    private async Task AssertClinicalCalculatorToolsEmitDotDecimalsAsync(
        SqlitePatientClinicalScope scope,
        PatientProfile adultProfile)
    {
        var ledger = new ClinicalTurnLedger();
        var ctx = new ClinicalScopedToolContext(
            scope,
            ledger,
            new StaticBiomedicalEvidenceProvider(_workspace.Clock),
            new OutboundPhiQueryFirewall(),
            new LlmPromptPiiScrubber(),
            LlmPromptPiiScrubber.ExtractKnownPatientNames(adultProfile),
            _workspace.Clock);

        IReadOnlyList<AIFunction> tools = ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalLabAnalyst, ctx);
        (string Name, Dictionary<string, object?> Args)[] invocations =
        [
            ("convert_lab_unit", new(StringComparer.Ordinal) { ["loincCode"] = "2345-7", ["value"] = 5.55m, ["fromUnit"] = "mmol/L", ["toUnit"] = "mg/dL" }),
            ("compute_egfr", new(StringComparer.Ordinal) { ["serumCreatinine"] = 88.42m, ["unit"] = "umol/L", ["standingHeightCm"] = 182.0m }),
            ("compute_bmi_and_growth", new(StringComparer.Ordinal) { ["weightKg"] = 78.5m, ["heightCm"] = 182.0m, ["waistCm"] = null }),
            ("compute_metabolic_and_lipid_indices", new(StringComparer.Ordinal) { ["fastingGlucose"] = 5.4m, ["glucoseUnit"] = "mmol/L", ["fastingInsulin"] = 11.2m, ["insulinUnit"] = "uIU/mL", ["totalCholesterol"] = 5.8m, ["hdlCholesterol"] = 1.3m, ["lipidUnit"] = "mmol/L" }),
            ("compute_fib4_and_longitudinal_trend", new(StringComparer.Ordinal) { ["trendLoincCode"] = null, ["astUnitsPerL"] = 42.5m, ["altUnitsPerL"] = 38.2m, ["platelets10E9PerL"] = 215.0m }),
        ];

        foreach ((string name, Dictionary<string, object?> args) in invocations)
        {
            AIFunction tool = tools.Single(t => string.Equals(t.Name, name, StringComparison.Ordinal));
            _ = await InvokeAiToolAsync(tool, args).ConfigureAwait(false);
        }

        string joinedDescriptions = string.Join(" | ", ledger.CalculationsByProvenanceId.Values);
        Assert.Contains("5.55 mmol/L", joinedDescriptions, StringComparison.Ordinal);
        Assert.DoesNotContain("5,55", joinedDescriptions, StringComparison.Ordinal);
        Assert.Contains("BMI(23.7", joinedDescriptions, StringComparison.Ordinal);
        Assert.DoesNotContain("BMI(23,7", joinedDescriptions, StringComparison.Ordinal);
        Assert.Contains("NonHDL(4.5", joinedDescriptions, StringComparison.Ordinal);
        Assert.DoesNotContain("NonHDL(4,5", joinedDescriptions, StringComparison.Ordinal);
    }

    private static async Task<object?> InvokeAiToolAsync(AIFunction tool, IDictionary<string, object?> arguments) =>
        await tool.InvokeAsync(new AIFunctionArguments(arguments, StringComparer.Ordinal)).ConfigureAwait(false);

    private async Task AssertClinicalOrchestratorPromptsEmitDotDecimalsAsync(SqlitePatientClinicalScope scope)
    {
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var transport = ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidenceProvider, _workspace.Clock);
        var orchestrator = new ClinicalHarnessOrchestrator(transport, evidenceProvider, _workspace.Clock);

        ClinicalTurnResultDto turn = await orchestrator.ExecuteTurnAsync(
            scope,
            "Prosím zhodnoť moje laboratorní výsledky štítné žlázy a kreatininu.").ConfigureAwait(false);
        Assert.True(turn.FinalVerdict.IsApproved);

        string synthesisPrompt = transport.CapturedRequests
            .Single(static r => r.Role == AgentRoleKind.ClinicalSynthesis)
            .ScrubbedUserPrompt;

        Assert.Contains("0.03 m[iU]/L", synthesisPrompt, StringComparison.Ordinal);
        Assert.Contains("88.42 umol/L", synthesisPrompt, StringComparison.Ordinal);
        Assert.Contains("12.5 ug", synthesisPrompt, StringComparison.Ordinal);
        Assert.Contains("BMI(23.7", synthesisPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("0,03 m[iU]/L", synthesisPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("88,42 umol/L", synthesisPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("12,5 ug", synthesisPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("BMI(23,7", synthesisPrompt, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Synthetic OpenAI-compatible test endpoint.")]
    public void SessionInferenceOptionsFactory_RuntimeStateDirectory_EnvironmentInheritance_AndGitHubTokenWiring_Verified()
    {
        string runtimeRoot = _workspace.CreateChildDirectory("adr012-runtime");
        string emptyJail = Path.Combine(runtimeRoot, "empty-jail");
        string copilotState = Path.Combine(runtimeRoot, "copilot-state");
        Directory.CreateDirectory(emptyJail);

        const string syntheticGitHubToken = "TEST_REDACTED_COPILOT_OAUTH_TOKEN_PLACEHOLDER";
        const string syntheticMasterKey = "TEST_REDACTED_MASTER_KEY_BASE64_PLACEHOLDER==";

        var hostEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOME"] = "/home/aimed-svc",
            ["PATH"] = "/usr/local/bin:/usr/bin:/bin",
            ["SSL_CERT_FILE"] = "/etc/ssl/certs/ca-certificates.crt",
            ["TELEGRAM__BOTTOKEN"] = TestConstants.GuardSafeTelegramBotToken,
            ["TELEGRAM__BOTUSERNAME"] = TestConstants.DefaultBotUsername,
            ["AIMED__MASTERKEYBASE64"] = syntheticMasterKey,
            ["AIMED__INFERENCE__APIKEY"] = TestConstants.RedactedApiKeyPlaceholder,
            ["COPILOT_GITHUB_TOKEN"] = syntheticGitHubToken,
        };

        CopilotHarnessOptions tokenHarness = VerifyCopilotTokenAndEnvironmentInheritance(emptyJail, copilotState, syntheticGitHubToken, hostEnv);
        VerifyLoggedInOAuthAndCustomTcpBaseDirectoryIsolation(emptyJail, copilotState, syntheticGitHubToken, hostEnv, tokenHarness);
    }

    private static CopilotHarnessOptions VerifyCopilotTokenAndEnvironmentInheritance(
        string emptyJail,
        string copilotState,
        string syntheticGitHubToken,
        Dictionary<string, string?> hostEnv)
    {
        var copilotAutoOptions = new LlmInferenceOptions
        {
            Mode = LlmInferenceMode.Copilot,
            Model = "auto",
            VerifierModel = "auto",
        };
        Assert.True(InferenceOptionsValidator.Validate(copilotAutoOptions).IsValid);

        var tokenHarness = new CopilotHarnessOptions
        {
            EmptyJailDirectory = emptyJail,
            RuntimeStateDirectory = copilotState,
            Inference = copilotAutoOptions,
        };

        CopilotClientOptions tokenClientOptions = SessionInferenceOptionsFactory.CreateClientOptions(tokenHarness, hostEnv);
        var stdioConn = Assert.IsType<SpawnedStdioRuntimeConnection>(tokenClientOptions.Runtime);
        Assert.Equal(emptyJail, stdioConn.WorkingDirectory);
        Assert.NotEqual(Path.GetFullPath(emptyJail), stdioConn.BaseDirectory, StringComparer.Ordinal);
        Assert.Equal(Path.GetFullPath(copilotState), stdioConn.BaseDirectory);
        Assert.True(Directory.Exists(copilotState));

        string probeFile = Path.Combine(copilotState, "state-write-probe.txt");
        File.WriteAllText(probeFile, "ok");
        Assert.True(File.Exists(probeFile));
        File.Delete(probeFile);

        IReadOnlyDictionary<string, string> childEnv = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(stdioConn.Environment);
        Assert.Equal("/home/aimed-svc", childEnv["HOME"]);
        Assert.Equal("/usr/local/bin:/usr/bin:/bin", childEnv["PATH"]);
        Assert.Equal("/etc/ssl/certs/ca-certificates.crt", childEnv["SSL_CERT_FILE"]);
        Assert.Equal(syntheticGitHubToken, childEnv["COPILOT_GITHUB_TOKEN"]);
        Assert.Equal("true", childEnv["COPILOT_TELEMETRY_DISABLED"]);
        Assert.False(childEnv.ContainsKey("TELEGRAM__BOTTOKEN"));
        Assert.False(childEnv.ContainsKey("TELEGRAM__BOTUSERNAME"));
        Assert.False(childEnv.ContainsKey("AIMED__MASTERKEYBASE64"));
        Assert.False(childEnv.ContainsKey("AIMED__INFERENCE__APIKEY"));

        Assert.NotNull(tokenClientOptions.GitHub);
        Assert.Equal(syntheticGitHubToken, tokenClientOptions.GitHub.Token);
        Assert.Equal(false, tokenClientOptions.GitHub.UseLoggedInUser);
        return tokenHarness;
    }

    [SuppressMessage("Minor Code Smell", "S1075:URIs should not be hardcoded", Justification = "Synthetic OpenAI-compatible test endpoint.")]
    private static void VerifyLoggedInOAuthAndCustomTcpBaseDirectoryIsolation(
        string emptyJail,
        string copilotState,
        string syntheticGitHubToken,
        Dictionary<string, string?> hostEnv,
        CopilotHarnessOptions tokenHarness)
    {
        var envWithoutToken = new Dictionary<string, string?>(hostEnv, StringComparer.OrdinalIgnoreCase);
        envWithoutToken.Remove("COPILOT_GITHUB_TOKEN");

        CopilotClientOptions loggedInClientOptions = SessionInferenceOptionsFactory.CreateClientOptions(tokenHarness, envWithoutToken);
        var loggedInStdio = Assert.IsType<SpawnedStdioRuntimeConnection>(loggedInClientOptions.Runtime);
        Assert.Equal(emptyJail, loggedInStdio.WorkingDirectory);
        Assert.Equal(Path.GetFullPath(copilotState), loggedInStdio.BaseDirectory);
        Assert.Equal(true, loggedInClientOptions.GitHub?.UseLoggedInUser);
        Assert.Null(loggedInClientOptions.GitHub?.Token);
        // Verify Microsoft.Copilot.SDK's CopilotClientMode.Empty constructor accepts logged-in user options without throwing.
        using CopilotClient validatedLoggedInClient = new(loggedInClientOptions);
        Assert.NotNull(validatedLoggedInClient);

        var customHarness = new CopilotHarnessOptions
        {
            EmptyJailDirectory = emptyJail,
            RuntimeStateDirectory = null,
            Transport = CopilotTransportKind.LoopbackTcp,
            GitHubToken = syntheticGitHubToken,
            Inference = new LlmInferenceOptions
            {
                Mode = LlmInferenceMode.OpenAiCompatible,
                BaseUrl = "https://vllm.internal.example/v1",
                Auth = InferenceAuthMode.ApiKey,
                ApiKey = TestConstants.RedactedApiKeyPlaceholder,
            },
        };

        Assert.DoesNotContain(syntheticGitHubToken, customHarness.ToString(), StringComparison.Ordinal);
        CopilotClientOptions tcpClientOptions = SessionInferenceOptionsFactory.CreateClientOptions(customHarness, envWithoutToken);
        var tcpConn = Assert.IsType<SpawnedTcpRuntimeConnection>(tcpClientOptions.Runtime);
        Assert.Equal(emptyJail, tcpConn.WorkingDirectory);
        Assert.NotEqual(Path.GetFullPath(emptyJail), tcpConn.BaseDirectory, StringComparer.Ordinal);
        Assert.Equal(Path.GetFullPath(copilotState), tcpConn.BaseDirectory);

        var turnReq = new AgentTurnRequest(AgentRoleKind.ClinicalSynthesis, AgentModelSlot.PrimaryReasoning, "Inst", "Prompt", [], "en", "sess-auto");
        CreateSessionOptions autoSession = new SessionInferenceOptionsFactory().CreateSessionOptions(tokenHarness, turnReq, TestContext.Current.CancellationToken);
        Assert.Null(autoSession.Model);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task SafetyDisclaimers_AndHarnessOrchestrators_StripAndForbidAllUnicodeEmojisAcrossEnRuCs_Async()
    {
        AssertAllSafetyDisclaimerCatalogStringsEmojiFree();

        string vaultDir = _workspace.CreateChildDirectory("harness-emoji-strip");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, CancellationToken.None).ConfigureAwait(true);

        (_, SqliteTrainerPatientScope adultTrainerScope, _, _) = await SeedTrainerHouseholdVaultAsync(factory).ConfigureAwait(true);
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using ScriptedCopilotAgentTransport emojiInjectingTransport = CreateEmojiInjectingTransport(evidenceProvider, _workspace.Clock);

        var clinicalScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(
                adultTrainerScope.ExecutionScope.UserId,
                adultTrainerScope.ExecutionScope.PatientId,
                PatientRelationship.Self,
                7001L,
                101,
                adultTrainerScope.ExecutionScope.DateOfBirth,
                adultTrainerScope.ExecutionScope.SexAtBirth,
                "en"),
            factory,
            _workspace.Clock);

        ClinicalTurnResultDto clinicalTurn = await new ClinicalHarnessOrchestrator(emojiInjectingTransport, evidenceProvider, _workspace.Clock)
            .ExecuteTurnAsync(clinicalScope, "Review my kidney labs", ct: TestContext.Current.CancellationToken)
            .ConfigureAwait(true);
        Assert.All(clinicalTurn.Advice.Claims, static c => EmojiToneGuard.AssertZeroEmojis(c.Statement, "ClinicalClaim.Statement"));
        Assert.All(clinicalTurn.Advice.ClarifyingQuestions, static q => EmojiToneGuard.AssertZeroEmojis(q, "ClinicalClaim.Question"));
        EmojiToneGuard.AssertZeroEmojis(clinicalTurn.Advice.DisclaimerText, "ClinicalAdvice.Disclaimer");

        PersonalTrainerTurnResultDto trainerTurn = await new PersonalTrainerHarnessOrchestrator(emojiInjectingTransport, evidenceProvider, _workspace.Clock)
            .ExecuteTurnAsync(adultTrainerScope, "Check my recovery note", ct: TestContext.Current.CancellationToken)
            .ConfigureAwait(true);
        EmojiToneGuard.AssertZeroEmojis(trainerTurn.CoachingMessageLocalized, "Trainer.CoachingMessage");
        EmojiToneGuard.AssertZeroEmojis(trainerTurn.DisclaimerText, "Trainer.Disclaimer");
    }

    private static void AssertAllSafetyDisclaimerCatalogStringsEmojiFree()
    {
        var mirroring = new LanguageMirroringService();
        string[] catalogLocales = ["en", "ru", "cs", "uk", "de", "es", "fr", "pl", "it", "pt"];
        foreach (string locale in catalogLocales)
        {
            string badge = SafetyDisclaimers.GetPediatricBadge(locale);
            string clinAdult = SafetyDisclaimers.GetClinicalDisclaimer(locale, isPediatric: false);
            string clinPed = SafetyDisclaimers.GetClinicalDisclaimer(locale, isPediatric: true);
            string trnAdult = SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, isPediatric: false);
            string trnYouth = SafetyDisclaimers.GetPersonalTrainerDisclaimer(locale, isPediatric: true);
            string emerg = SafetyDisclaimers.GetEmergencyClinicalBanner(locale, ["CHEST_PAIN"]);
            string stop = SafetyDisclaimers.GetExertionalStopBanner(locale, ["SYNCOPE"]);

            EmojiToneGuard.AssertZeroEmojis(badge, $"PediatricBadge[{locale}]");
            EmojiToneGuard.AssertZeroEmojis(clinAdult, $"ClinicalDisclaimerAdult[{locale}]");
            EmojiToneGuard.AssertZeroEmojis(clinPed, $"ClinicalDisclaimerPediatric[{locale}]");
            EmojiToneGuard.AssertZeroEmojis(trnAdult, $"TrainerDisclaimerAdult[{locale}]");
            EmojiToneGuard.AssertZeroEmojis(trnYouth, $"TrainerDisclaimerYouth[{locale}]");
            EmojiToneGuard.AssertZeroEmojis(emerg, $"EmergencyBanner[{locale}]");
            EmojiToneGuard.AssertZeroEmojis(stop, $"ExertionalBanner[{locale}]");

            Assert.True(mirroring.VerifyProseMatchesLocale(clinAdult, locale).IsCompliant, $"ClinicalAdult[{locale}] failed locale purity.");
            Assert.True(mirroring.VerifyProseMatchesLocale(clinPed, locale).IsCompliant, $"ClinicalPediatric[{locale}] failed locale purity.");
            Assert.True(mirroring.VerifyProseMatchesLocale(trnAdult, locale).IsCompliant, $"TrainerAdult[{locale}] failed locale purity.");
            Assert.True(mirroring.VerifyProseMatchesLocale(trnYouth, locale).IsCompliant, $"TrainerYouth[{locale}] failed locale purity.");
            Assert.True(mirroring.VerifyProseMatchesLocale(emerg, locale).IsCompliant, $"Emergency[{locale}] failed locale purity.");
            Assert.True(mirroring.VerifyProseMatchesLocale(stop, locale).IsCompliant, $"ExertionalStop[{locale}] failed locale purity.");
        }

        string pollutedSample = "\U0001FA7A General Physician \u2705 \u26A0\uFE0F \U0001F3CB\uFE0F \u270F\uFE0F \U0001F4C8 Clean clinical note.";
        string sanitizedSample = SafetyDisclaimers.StripEmojisAndDecorativeSymbols(pollutedSample);
        EmojiToneGuard.AssertZeroEmojis(sanitizedSample, "SanitizedSample");
        Assert.Contains("General Physician", sanitizedSample, StringComparison.Ordinal);
        Assert.Contains("Clean clinical note.", sanitizedSample, StringComparison.Ordinal);
    }

    private static ScriptedCopilotAgentTransport CreateEmojiInjectingTransport(
        StaticBiomedicalEvidenceProvider evidenceProvider,
        TimeProvider timeProvider)
    {
        EvidenceChunk chunk = evidenceProvider.ConfiguredChunks[0];
        return new ScriptedCopilotAgentTransport((req, ct) => req.Role switch
        {
            AgentRoleKind.ClinicalSynthesis => Task.FromResult<object>(new GroundedClinicalAdviceDto(
                DetectedLocale: "en",
                EmergencyEscalationTriggered: false,
                EmergencyEscalationBanner: null,
                Claims:
                [
                    new ClinicalClaimDto(
                        UuidV7.NewUuidV7(),
                        ClinicalAdviceSection.Labs,
                        ClinicalClaimKind.GuidelineRecommendation,
                        "\u2705 \U0001FA7A Renal markers remain stable within age-adjusted intervals \U0001F4C8.",
                        [],
                        [],
                        [chunk.ChunkId],
                        [new EvidenceCitationDto(chunk.SourceId, chunk.ChunkId, chunk.Tier, chunk.CanonicalExternalId, chunk.Title)]),
                ],
                ClarifyingQuestions: ["\u26A0\uFE0F Have you started any new supplements recently?"],
                DisclaimerText: "\U0001FA7A " + SafetyDisclaimers.GetClinicalDisclaimer("en", isPediatric: false))),
            AgentRoleKind.PersonalTrainerCoach => Task.FromResult<object>(new PersonalTrainerAgentDraftDto(
                TargetLocale: "en",
                CoachingMessageLocalized: "\U0001F3CB\uFE0F \u2705 Goal and conditioning note updated without decorative symbols \u270F\uFE0F.",
                ProposedRoutine: null,
                DisclaimerText: "\u26A0\uFE0F " + SafetyDisclaimers.GetPersonalTrainerDisclaimer("en", isPediatric: false))),
            _ => ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, timeProvider, ct),
        });
    }

    private sealed class StaticElicitationBridge(string answerText) : IElicitationBridge
    {
        public Task<ElicitationResponseDto?> RequestClarificationAsync(ElicitationPromptDto prompt, CancellationToken ct) =>
            Task.FromResult<ElicitationResponseDto?>(new ElicitationResponseDto(true, answerText, DeclinedOrCancelled: false));
    }

    private sealed class TaintedMedicalProfileTrainerScope(DateTimeOffset nowUtc) : ITrainerPatientScope
    {
        public TrainerExecutionScope ExecutionScope { get; } = new(
            userId: UuidV7.NewUuidV7(nowUtc),
            patientId: UuidV7.NewUuidV7(nowUtc.AddMilliseconds(1)),
            relationship: PatientRelationship.Self,
            telegramChatId: 7001L,
            messageThreadId: 120,
            dateOfBirth: new DateOnly(1984, 5, 12),
            sexAtBirth: SexAtBirth.Male,
            detectedTurnLanguage: "en");

        public Task<TrainingGoalDto?> GetActiveTrainingGoalAsync(CancellationToken ct) =>
            Task.FromResult<TrainingGoalDto?>(null);

        public Task<TrainingGoalDto> SetTrainingGoalAsync(SetTrainingGoalRequestDto request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<WorkoutSessionLoggedDto> LogWorkoutSessionAsync(LogWorkoutSessionRequestDto request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<WorkoutSetUpdatedDto> UpdateWorkoutSetAsync(UpdateWorkoutSetRequestDto request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<TrainingDiaryAnalysisDto> GetTrainingDiaryAnalysisAsync(int lookbackDays, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<ReadOnlyMedicalTrainingProfileDto> GetReadOnlyMedicalTrainingProfileAsync(CancellationToken ct)
        {
            Guid snapId = UuidV7.NewUuidV7(nowUtc);
            Guid constraintId = UuidV7.NewUuidV7(nowUtc.AddMilliseconds(2));
            string taintedJson =
                "{\"patient_note\":\"Jan Novák email jan.novak@clinic.example tel +420 602 111 222 RČ 840512/0000\"," +
                "\"affected_structures\":[\"Right subscapularis tendon of Jan Novák (+420 602 111 222)\"]}";

            return Task.FromResult(new ReadOnlyMedicalTrainingProfileDto(
                SnapshotId: snapId,
                CapturedAtUtc: nowUtc,
                ChronologicalAgeYears: 42,
                SexAtBirth: SexAtBirth.Male,
                IsPediatricYouthAthlete: false,
                PediatricGuardrails: null,
                Anthropometrics: new AnthropometricTrainingSummaryDto(78.5m, 182.0m, 23.70m, null, null, null, nowUtc),
                ActiveInjuriesAndPainHistory:
                [
                    new OrthopedicConstraintDto(
                        ConstraintId: constraintId,
                        ConditionLabel: "Subscapularis strain reported by Jan Novák (jan.novak@clinic.example)",
                        Acuity: InjuryAcuity.Subacute,
                        AffectedStructures: ["Right subscapularis tendon of Jan Novák (+420 602 111 222, RČ 840512/0000)"],
                        ContraindicatedVectorsUnmodified: ["vertical_push"]),
                ],
                ChronicConditions: [],
                RelevantLabs: [],
                ActiveMedicationWarnings: [],
                CanonicalSnapshotJson: taintedJson));
        }

        public Task<TrainingRoutineSavedDto> SaveTrainingRoutineAsync(
            TrainingRoutineProposalDto proposal,
            string medicalConstraintsSnapshotJson,
            CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task LlmPromptPiiScrubber_AndClinicalHarnessOrchestrator_ScrubTitledAndCommaInvertedHeaders_AliasCommits_AndLabeledBirthDates_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        VerifyScrubberTitledInvertedNamesAndLabeledBirthDates();

        string vaultDir = _workspace.CreateChildDirectory("adr012-pii-doc-alias-scrub");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        JsonElement[] capturedToolDocs = [];
        using var transport = new ScriptedCopilotAgentTransport(async (req, token) =>
        {
            if (req.Role == AgentRoleKind.ClinicalLabAnalyst)
            {
                capturedToolDocs = (await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement[]>(
                    req,
                    "get_clinical_document_excerpts",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxResults"] = 10 },
                    token).ConfigureAwait(false)) ?? [];
            }

            return await ScriptedCopilotAgentTransport.DispatchDefaultRoleAsync(req, evidenceProvider, _workspace.Clock, token).ConfigureAwait(false);
        });

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidenceProvider, agentTransport: transport);
        (Guid userId, PatientProfile afterUpload, int clinicalThreadId) = await OnboardHonzaAndUploadTitledPdfAsync(graph, ct).ConfigureAwait(true);
        await SeedHistoricalConsultDocumentWithInvertedHeadersAsync(graph.VaultRepo, userId, afterUpload.PatientId, ct).ConfigureAwait(true);

        int reqCountBeforeTurn = transport.CapturedRequests.Count;
        await graph.Dispatcher.DispatchUpdateAsync(
            new BotInboundUpdate(3, 9301L, true, 9301L, clinicalThreadId, "Prosím zhodnoť moje uložené lékařské zprávy."), ct).ConfigureAwait(true);

        AgentTurnRequest[] turnRequests = transport.CapturedRequests.Skip(reqCountBeforeTurn).ToArray();
        Assert.NotEmpty(turnRequests);
        Assert.NotEmpty(capturedToolDocs);

        string combinedExcerpts = string.Join(
            "\n",
            capturedToolDocs.Select(static d => d.GetProperty("extractedRedactedText").GetString() ?? string.Empty));
        Assert.Contains(LlmPromptPiiScrubber.PatientToken, combinedExcerpts, StringComparison.Ordinal);
        Assert.Contains(LlmPromptPiiScrubber.RedactedDobToken, combinedExcerpts, StringComparison.Ordinal);

        foreach (string textToInspect in turnRequests.Select(static r => r.ScrubbedUserPrompt).Append(combinedExcerpts))
        {
            AssertNoLeakedNamesOrBirthDates(textToInspect);
        }
    }

    private async Task<(Guid UserId, PatientProfile Profile, int ClinicalThreadId)> OnboardHonzaAndUploadTitledPdfAsync(
        DisposableHostGraph graph,
        CancellationToken ct)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        GeneratedInviteToken invite = InviteTokenGenerator.Generate();
        _ = await graph.ControlRepo.CreateAccountWithInviteAsync(
            new CreateAccountRequest(userId, UuidV7.NewUuidV7(now), "Honza", VaultKeyManager.GenerateAccountSalt(), invite.TokenSha256, 30, "cs", now),
            ct).ConfigureAwait(false);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(1, 9301L, true, 9301L, 0, $"/start {invite.PlaintextToken}", MessageId: 10), ct).ConfigureAwait(false);
        PatientProfile initialSelf = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, ct).ConfigureAwait(false));
        int clinicalThreadId = graph.Transport.CreatedForumTopics
            .Single(static t => t.Title.StartsWith("General Physician", StringComparison.Ordinal)).ThreadId;

        _ = await graph.VaultRepo.UpdatePatientDemographicsAsync(
            userId, initialSelf.PatientId, new DateOnly(1984, 5, 12), SexAtBirth.Male, ct: ct).ConfigureAwait(false);

        ReadOnlyMemory<byte> titledPdf = SyntheticClinicalPdfGenerator.GeneratePdfBytes(new SyntheticClinicalPdfSpec(
            "cs-CZ",
            "Ing. Jan Novák",
            new DateOnly(1984, 5, 12),
            null,
            "Syntetická Biochemie Praha",
            now,
            [new SyntheticLabPdfRowSpec("Glukóza", "5,40", "mmol/L", "3,9 - 5,6")],
            UseFlateCompression: true,
            EncodeStringsAsUtf16Hex: false));
        graph.Transport.RegisterDownloadableFile("titled-pdf-1", titledPdf);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(
            2, 9301L, true, 9301L, clinicalThreadId, MessageId: 20,
            DocumentAttachment: new BotDocumentAttachment("titled-pdf-1", "nalaz.pdf", "application/pdf", titledPdf.Length)), ct).ConfigureAwait(false);

        PatientProfile afterUpload = Assert.Single(await graph.VaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, ct).ConfigureAwait(false));
        Assert.Contains("Ing. Jan Novák", afterUpload.VerifiedNameAliases, StringComparer.OrdinalIgnoreCase);
        return (userId, afterUpload, clinicalThreadId);
    }

    private async Task SeedHistoricalConsultDocumentWithInvertedHeadersAsync(
        SqliteMedicalVaultRepository vaultRepo,
        Guid userId,
        Guid patientId,
        CancellationToken ct)
    {
        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid histDocId = UuidV7.NewUuidV7(now.AddSeconds(5));
        Guid histBlobId = UuidV7.NewUuidV7(now.AddSeconds(6));
        await vaultRepo.CommitVerifiedDocumentWithObservationsAsync(
            userId,
            new ClinicalDocumentRecord(
                histDocId,
                patientId,
                histBlobId,
                new string('c', 64),
                $"blobs/{UuidV7.FormatCanonical(histBlobId)}.enc",
                256,
                "application/pdf",
                "konzilium.pdf",
                ClinicalDocumentKind.SpecialistConsult,
                DocumentVerificationState.Verified,
                "cs-CZ",
                "Poliklinika Praha",
                now.AddDays(-1),
                now.AddDays(-1),
                "DeterministicPdfExtractor/v2",
                0.95m,
                DocumentIdentityMatchMode.ExactMatch,
                "MUDr. Karel Dvořák",
                new DateOnly(1984, 5, 12),
                now.AddSeconds(6),
                ExtractedRedactedText:
                    "Pacient: Ing. Jan Novák | Záznam: Novák, Jan | Konzilium: Dvořák, Karel | " +
                    "Narozen 12.5.1984 | Nar.: 12.05.1984 | Datum narození: 1984-05-12 | DOB: 1984-05-12 | Glykémie v normě."),
            [],
            ct).ConfigureAwait(false);
    }

    private static void VerifyScrubberTitledInvertedNamesAndLabeledBirthDates()
    {
        var scrubber = new LlmPromptPiiScrubber();
        const string rawExcerpt =
            "Pacient: Ing. Jan Novák | Pacientka: MUDr. Eva Svobodová, Ph.D. | Patient: Mgr. Petr Horák | " +
            "Patient Name: Dr. John A. Doe | Full Name: Mr. Robert King | Patient: Mrs. Anna Bell | " +
            "Pacient: Novák, Jan | Pacient: SVOBODA, Martin | " +
            "Narozen 12.5.1984 | Nar.: 12.05.1984 | Datum narození: 1984-05-12 | " +
            "DOB: 1984-05-12 | Date of Birth: 05/12/1984 | Дата рождения: 12.05.1984 | Kreatinin 84 umol/L.";

        string scrubbed = scrubber.Scrub(rawExcerpt);
        Assert.Contains(LlmPromptPiiScrubber.PatientToken, scrubbed, StringComparison.Ordinal);
        Assert.Contains(LlmPromptPiiScrubber.RedactedDobToken, scrubbed, StringComparison.Ordinal);
        Assert.Contains("Kreatinin 84 umol/L.", scrubbed, StringComparison.Ordinal);

        string[] forbiddenTokens =
        [
            "Jan", "Novák", "Eva", "Svobodová", "Petr", "Horák",
            "John", "Doe", "Robert", "King", "Anna", "Bell",
            "SVOBODA", "Martin",
            "12.5.1984", "12.05.1984", "1984-05-12", "05/12/1984",
        ];
        foreach (string forbidden in forbiddenTokens)
        {
            Assert.DoesNotContain(forbidden, scrubbed, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertNoLeakedNamesOrBirthDates(string text)
    {
        string[] forbidden =
        [
            "Jan Novák", "Novák", "Novak", "Honza", "Karel", "Dvořák", "Dvorak",
            "12.5.1984", "12.05.1984", "1984-05-12",
        ];
        foreach (string token in forbidden)
        {
            Assert.DoesNotContain(token, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static readonly string[] _amoxicillinAllergy = ["Amoxicillin"];

    [Fact]
    [Trait("Tier", "Unit")]
    public async Task UpdatePatientDemographics_LocksConfirmedPediatricAndAdultDob_ExcludesSynthesisRole_AndKeepsApproximateAgeUnconfirmed_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string vaultDir = _workspace.CreateChildDirectory("adr012-demographics-lockdown");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        DateTimeOffset now = _workspace.Clock.GetUtcNow();
        Guid userId = UuidV7.NewUuidV7(now);
        await MedicalVaultSchemaMigrator.ProvisionAndMigrateUserVaultAsync(userId, factory, _workspace.Clock, ct).ConfigureAwait(true);
        var vaultRepo = new SqliteMedicalVaultRepository(factory, _workspace.Clock);

        await VerifyApproximateAgeVsExactAdultDobConfirmationAsync(factory, vaultRepo, userId, now, ct).ConfigureAwait(true);
        await VerifyConfirmedPediatricDobImmutabilityAndMismatchGuardAsync(factory, vaultRepo, userId, now, ct).ConfigureAwait(true);
    }

    private async Task VerifyApproximateAgeVsExactAdultDobConfirmationAsync(
        SqlCipherConnectionFactory factory,
        SqliteMedicalVaultRepository vaultRepo,
        Guid userId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        PatientProfile unconfirmedSelf = await vaultRepo.UpsertPatientProfileAsync(
            userId,
            PatientProfile.CreateUnconfirmedSelf(UuidV7.NewUuidV7(now.AddSeconds(1)), "Martin Synth", now),
            ct).ConfigureAwait(false);
        var unconfirmedScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, unconfirmedSelf.PatientId, PatientRelationship.Self, 9401L, 101, unconfirmedSelf.DateOfBirth, unconfirmedSelf.SexAtBirth, "en", isDemographicsConfirmed: false),
            factory,
            _workspace.Clock);

        VerifyDemographicsToolRoleIsolation(unconfirmedScope, unconfirmedSelf);

        AIFunction triageDemoTool = CreateTriageDemographicsTool(unconfirmedScope, unconfirmedSelf);
        _ = await InvokeAiToolAsync(triageDemoTool, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dateOfBirthIso"] = null,
            ["approximateAgeYears"] = 31,
            ["sexAtBirth"] = "female",
            ["knownAllergies"] = null,
            ["chronicConditions"] = null,
        }).ConfigureAwait(false);

        PatientProfile afterApproxAge = (await vaultRepo.GetPatientByIdAsync(userId, unconfirmedSelf.PatientId, ct).ConfigureAwait(false))!;
        Assert.False(afterApproxAge.IsDemographicsConfirmed);
        Assert.Equal(SexAtBirth.Female, afterApproxAge.SexAtBirth);
        Assert.Equal(31, afterApproxAge.GetCurrentAge(_workspace.Clock).Years);

        DateOnly confirmedAdultDob = new(1995, 8, 21);
        _ = await InvokeAiToolAsync(triageDemoTool, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dateOfBirthIso"] = "1995-08-21",
            ["approximateAgeYears"] = null,
            ["sexAtBirth"] = null,
            ["knownAllergies"] = null,
            ["chronicConditions"] = null,
        }).ConfigureAwait(false);

        PatientProfile confirmedAdult = (await vaultRepo.GetPatientByIdAsync(userId, unconfirmedSelf.PatientId, ct).ConfigureAwait(false))!;
        Assert.True(confirmedAdult.IsDemographicsConfirmed);
        Assert.Equal(confirmedAdultDob, confirmedAdult.DateOfBirth);

        _ = await InvokeAiToolAsync(triageDemoTool, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dateOfBirthIso"] = "2015-01-01",
            ["approximateAgeYears"] = 11,
            ["sexAtBirth"] = null,
            ["knownAllergies"] = null,
            ["chronicConditions"] = null,
        }).ConfigureAwait(false);

        PatientProfile afterAdultOverwriteAttempt = (await vaultRepo.GetPatientByIdAsync(userId, unconfirmedSelf.PatientId, ct).ConfigureAwait(false))!;
        Assert.Equal(confirmedAdultDob, afterAdultOverwriteAttempt.DateOfBirth);
        Assert.True(afterAdultOverwriteAttempt.IsDemographicsConfirmed);
    }

    private async Task VerifyConfirmedPediatricDobImmutabilityAndMismatchGuardAsync(
        SqlCipherConnectionFactory factory,
        SqliteMedicalVaultRepository vaultRepo,
        Guid userId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        DateOnly childDob = new(2017, 5, 10);
        PatientProfile confirmedChild = await vaultRepo.UpsertPatientProfileAsync(
            userId,
            new PatientProfile(
                UuidV7.NewUuidV7(now.AddSeconds(2)),
                PatientRelationship.Child,
                "Tomas Synth",
                "Tomas Synth",
                [],
                SexAtBirth.Male,
                childDob,
                null,
                [],
                [],
                IsArchived: false,
                now,
                now,
                IsDemographicsConfirmed: true),
            ct).ConfigureAwait(false);

        var childScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(userId, confirmedChild.PatientId, PatientRelationship.Child, 9401L, 102, confirmedChild.DateOfBirth, confirmedChild.SexAtBirth, "en", isDemographicsConfirmed: true),
            factory,
            _workspace.Clock);
        AIFunction childDemoTool = CreateTriageDemographicsTool(childScope, confirmedChild);

        _ = await InvokeAiToolAsync(childDemoTool, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dateOfBirthIso"] = "1980-01-01",
            ["approximateAgeYears"] = 46,
            ["sexAtBirth"] = "male",
            ["knownAllergies"] = _amoxicillinAllergy,
            ["chronicConditions"] = null,
        }).ConfigureAwait(false);

        PatientProfile afterRepoOverwriteAttempt = await vaultRepo.UpdatePatientDemographicsAsync(
            userId,
            confirmedChild.PatientId,
            new DateOnly(1980, 1, 1),
            SexAtBirth.Male,
            ct: ct).ConfigureAwait(false);

        Assert.Equal(childDob, afterRepoOverwriteAttempt.DateOfBirth);
        Assert.True(afterRepoOverwriteAttempt.IsDemographicsConfirmed);
        Assert.True(afterRepoOverwriteAttempt.GetCurrentAge(_workspace.Clock).IsPediatric);
        Assert.Contains("Amoxicillin", afterRepoOverwriteAttempt.KnownAllergies, StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<PatientProfile> household = await vaultRepo.ListHouseholdPatientsAsync(userId, includeArchived: false, ct).ConfigureAwait(false);
        DocumentIdentityCheckResult hardConflict = PdfPatientIdentityEvaluator.Evaluate(
            afterRepoOverwriteAttempt,
            household,
            "Tomas Synth",
            new DateOnly(1980, 1, 1));
        Assert.True(hardConflict.HasHardDobConflict);
        Assert.False(hardConflict.CanCommitDirectlyToActivePatient);
    }

    private void VerifyDemographicsToolRoleIsolation(SqlitePatientClinicalScope scope, PatientProfile profile)
    {
        var ctx = new ClinicalScopedToolContext(
            scope,
            new ClinicalTurnLedger(),
            new StaticBiomedicalEvidenceProvider(_workspace.Clock),
            new OutboundPhiQueryFirewall(),
            new LlmPromptPiiScrubber(),
            LlmPromptPiiScrubber.ExtractKnownPatientNames(profile),
            _workspace.Clock);

        IReadOnlyList<AIFunction> triageTools = ClinicalScopedToolFactory.CreateToolsForRole(AgentRoleKind.ClinicalTriageRouter, ctx);
        Assert.Contains(triageTools, static t => string.Equals(t.Name, "update_patient_demographics", StringComparison.Ordinal));
        Assert.DoesNotContain(triageTools, static t => string.Equals(t.Name, "get_clinical_document_excerpts", StringComparison.Ordinal));

        AgentRoleKind[] rolesForbiddenFromDemographicsWrite =
        [
            AgentRoleKind.ClinicalLabAnalyst,
            AgentRoleKind.SpecialistEndocrinology,
            AgentRoleKind.SpecialistGastroenterology,
            AgentRoleKind.SpecialistDermatology,
            AgentRoleKind.SpecialistPediatrics,
            AgentRoleKind.ClinicalSynthesis,
            AgentRoleKind.ClinicalEntailmentVerifier,
        ];

        foreach (AgentRoleKind role in rolesForbiddenFromDemographicsWrite)
        {
            IReadOnlyList<AIFunction> roleTools = ClinicalScopedToolFactory.CreateToolsForRole(role, ctx);
            Assert.DoesNotContain(roleTools, static t => string.Equals(t.Name, "update_patient_demographics", StringComparison.Ordinal));
        }
    }

    private AIFunction CreateTriageDemographicsTool(SqlitePatientClinicalScope scope, PatientProfile profile)
    {
        var ctx = new ClinicalScopedToolContext(
            scope,
            new ClinicalTurnLedger(),
            new StaticBiomedicalEvidenceProvider(_workspace.Clock),
            new OutboundPhiQueryFirewall(),
            new LlmPromptPiiScrubber(),
            LlmPromptPiiScrubber.ExtractKnownPatientNames(profile),
            _workspace.Clock);
        return ClinicalScopedToolFactory
            .CreateToolsForRole(AgentRoleKind.ClinicalTriageRouter, ctx)
            .Single(static t => string.Equals(t.Name, "update_patient_demographics", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void SessionOptions_IncludedBuiltInAgentsEmpty_AndStructuredResponseNormalizer_HardenLiveCopilotPayloads()
    {
        string emptyJail = _workspace.CreateChildDirectory("session-empty-builtin-jail");
        var harness = new CopilotHarnessOptions
        {
            EmptyJailDirectory = emptyJail,
            Inference = new LlmInferenceOptions { Mode = LlmInferenceMode.Copilot, Model = "gemini-4-neon", VerifierModel = "gemini-4-carbon" },
        };

        var factory = new SessionInferenceOptionsFactory();
        CreateSessionOptions triageSession = factory.CreateSessionOptions(
            harness,
            new AgentTurnRequest(AgentRoleKind.ClinicalTriageRouter, AgentModelSlot.PrimaryReasoning, "Inst", "Prompt", [], "en"),
            TestContext.Current.CancellationToken);
        CreateSessionOptions synthesisSession = factory.CreateSessionOptions(
            harness,
            new AgentTurnRequest(AgentRoleKind.ClinicalSynthesis, AgentModelSlot.PrimaryReasoning, "Inst", "Prompt", [], "en"),
            TestContext.Current.CancellationToken);

        Assert.NotNull(triageSession.Agents?.IncludedBuiltInAgents);
        Assert.Empty(triageSession.Agents.IncludedBuiltInAgents);
        Assert.Null(triageSession.Agents.ExcludedBuiltInAgents);
        Assert.Equal("low", triageSession.Inference?.ReasoningEffort);
        Assert.Equal("medium", synthesisSession.Inference?.ReasoningEffort);

        JsonSerializerOptions tolerant = StructuredResponseNormalizer.CreateTolerantWireOptions();
        ClinicalTriagePlanDto? parsedTriage = JsonSerializer.Deserialize<ClinicalTriagePlanDto>(
            """{"requiresClarificationBeforeAdvice":false,"selectedSpecialists":["endocrinology","internal_medicine"]}""",
            tolerant);
        Assert.NotNull(parsedTriage);
        ClinicalTriagePlanDto normalizedTriage = StructuredResponseNormalizer.Normalize(parsedTriage);
        Assert.NotNull(normalizedTriage.SuggestedQuestionChoices);
        Assert.NotNull(normalizedTriage.CanonicalEvidenceQueries);
        Assert.Equal(2, normalizedTriage.SelectedSpecialists.Count);

        EntailmentVerdictDto? unknownVerdict = JsonSerializer.Deserialize<EntailmentVerdictDto>(
            """{"decision":"unknown_value","localePurityVerified":true,"emergencyHandlingVerified":true,"pediatricSafetyVerified":true,"antiSycophancyVerified":true,"claimVerdicts":[{"claimId":"01941f29-7c00-77c1-aabf-61769bb98b34","verdict":"invented_status"}]}""",
            tolerant);
        Assert.NotNull(unknownVerdict);
        Assert.Equal(VerdictDecision.Block, unknownVerdict.Decision);
        Assert.False(unknownVerdict.IsApproved);
    }

    [Fact]
    [Trait("Tier", "Unit")]
    public void LanguageMirroringService_DetectsAndVerifiesExtendedWorldLocales_WithoutClampingToEnglish()
    {
        var mirroring = new LanguageMirroringService();
        (string RawTag, string ExpectedNormalized)[] tagCases =
        [
            ("uk-UA", "uk"), ("ua", "uk"), ("de-DE", "de"), ("es-419", "es"), ("fr-CA", "fr"),
            ("pl-PL", "pl"), ("it-IT", "it"), ("pt_BR", "pt"), ("nl-NL", "nl"), ("tr-TR", "tr"),
            ("ja-JP", "ja"), ("cz-CZ", "cs"), ("ru-RU", "ru"), ("en-GB", "en"), ("???", "en"),
        ];
        foreach ((string rawTag, string expectedNorm) in tagCases)
        {
            Assert.Equal(expectedNorm, LanguageMirroringService.NormalizeLocale(rawTag));
        }

        (string Prompt, string Fallback, string ExpectedLocale)[] promptCases =
        [
            ("Привіт, поясніть мої аналізи крові та креатинін", "en", "uk"),
            ("Hallo, bitte erkläre meine Blutwerte und Schilddrüse", "en", "de"),
            ("Hola, ¿puedes explicar mis análisis de sangre por favor?", "en", "es"),
            ("Bonjour, pouvez-vous analyser mes résultats sanguins ?", "en", "fr"),
            ("Cześć, proszę o analizę moich wyników badań krwi", "en", "pl"),
            ("Ciao, puoi controllare i miei esami del sangue per favore?", "en", "it"),
            ("Olá, você pode avaliar meus exames de sangue?", "en", "pt"),
            ("Kun je mijn bloedwaarden controleren?", "nl", "nl"),
            ("Merhaba, kan değerlerimi kontrol eder misin?", "tr", "tr"),
            ("2026-05-10", "de", "de"),
            ("TSH 0.03 mIU/L", "uk", "uk"),
        ];
        foreach ((string prompt, string fallback, string expectedLocale) in promptCases)
        {
            Assert.Equal(expectedLocale, mirroring.DetectUserTurnLocale(prompt, fallback));
        }

        Assert.False(LanguageMirroringService.TryDetectExplicitTurnLocale("10 85", out _));
        Assert.False(LanguageMirroringService.TryDetectExplicitTurnLocale("TSH 0.03 mIU/L", out _));

        // Ukrainian output rejects Russian-only Cyrillic drift; non-English Latin locales reject English drift
        Assert.True(mirroring.VerifyProseMatchesLocale("Показники функції нирок перебувають у межах вікової норми.", "uk").IsCompliant);
        Assert.False(mirroring.VerifyProseMatchesLocale("Лабораторные показатели находятся в пределах возрастной нормы.", "uk").IsCompliant);
        Assert.True(mirroring.VerifyProseMatchesLocale("Die Nierenwerte liegen im altersentsprechenden Referenzbereich; glukoza i fosfataza stabilne.", "pl").IsCompliant);
        Assert.False(mirroring.VerifyProseMatchesLocale("Your renal markers were evaluated against reference intervals with your physician.", "de").IsCompliant);
        Assert.True(mirroring.VerifyProseMatchesLocale("Uw nierfunctiewaarden liggen binnen het referentiebereik.", "nl").IsCompliant);
    }

    [Fact]
    public async Task ClinicalAndTrainerOrchestrators_AndSafetyGates_ApproveNonEnRuCsLocales_WithoutLocaleTagMismatch_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string vaultDir = _workspace.CreateChildDirectory("non-en-ru-cs-orchestrators");
        using var keyManager = new VaultKeyManager(vaultDir);
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);

        (Guid userId, SqliteTrainerPatientScope adultTrainerBase, SqliteTrainerPatientScope youthTrainerBase, _) =
            await SeedTrainerHouseholdVaultAsync(factory).ConfigureAwait(true);
        var evidenceProvider = new StaticBiomedicalEvidenceProvider(_workspace.Clock);
        using var transport = ScriptedCopilotAgentTransport.CreateDefaultGroundedTransport(evidenceProvider, _workspace.Clock);
        var clinicalOrchestrator = new ClinicalHarnessOrchestrator(transport, evidenceProvider, _workspace.Clock);
        var trainerOrchestrator = new PersonalTrainerHarnessOrchestrator(transport, evidenceProvider, _workspace.Clock);

        (string Locale, string ClinicalPrompt, string TrainerPrompt)[] cases =
        [
            ("uk", "Привіт, оціни мої показники нирок за аналізами", "Склади мій наступний план тренувань"),
            ("de", "Hallo, bitte prüfe meine Nierenwerte im Labor", "Bitte erstelle meinen nächsten Trainingsplan"),
            ("es", "Hola, por favor revisa mis análisis de riñón", "Por favor prepara mi rutina de entrenamiento"),
            ("fr", "Bonjour, pouvez-vous vérifier mes analyses rénales ?", "Merci de préparer ma séance d'entraînement"),
            ("pl", "Cześć, proszę sprawdzić moje wyniki badań nerek", "Proszę ułożyć mój plan treningowy"),
            ("it", "Ciao, puoi valutare i miei esami del sangue?", "Puoi preparare la mia scheda di allenamento?"),
            ("pt", "Olá, pode avaliar meus exames de sangue?", "Pode preparar meu treino da semana?"),
            ("nl", "Kun je mijn nierwaarden beoordelen?", "Kun je mijn volgende trainingsschema maken?"),
        ];

        foreach ((string locale, string clinicalPrompt, string trainerPrompt) in cases)
        {
            await AssertLocalizedClinicalAndYouthTrainerTurnsApprovedAsync(
                factory, userId, adultTrainerBase, youthTrainerBase, clinicalOrchestrator, trainerOrchestrator, locale, clinicalPrompt, trainerPrompt, ct)
                .ConfigureAwait(true);
        }
    }

    private async Task AssertLocalizedClinicalAndYouthTrainerTurnsApprovedAsync(
        SqlCipherConnectionFactory factory,
        Guid userId,
        SqliteTrainerPatientScope adultTrainerBase,
        SqliteTrainerPatientScope youthTrainerBase,
        ClinicalHarnessOrchestrator clinicalOrchestrator,
        PersonalTrainerHarnessOrchestrator trainerOrchestrator,
        string locale,
        string clinicalPrompt,
        string trainerPrompt,
        CancellationToken ct)
    {
        var clinicalScope = new SqlitePatientClinicalScope(
            new PatientExecutionScope(
                userId,
                youthTrainerBase.ExecutionScope.PatientId,
                PatientRelationship.Child,
                7001L,
                201,
                youthTrainerBase.ExecutionScope.DateOfBirth,
                youthTrainerBase.ExecutionScope.SexAtBirth,
                locale),
            factory,
            _workspace.Clock);

        ClinicalTurnResultDto clinTurn = await clinicalOrchestrator.ExecuteTurnAsync(clinicalScope, clinicalPrompt, ct: ct).ConfigureAwait(false);
        Assert.True(clinTurn.FinalVerdict.IsApproved, $"Clinical turn for '{locale}' blocked: {string.Join("; ", clinTurn.FinalVerdict.RevisionDirectives.Select(static d => d.DefectCode))}");
        Assert.False(clinTurn.UsedDeterministicSafeFallback);
        Assert.Equal(locale, clinTurn.Advice.DetectedLocale);
        Assert.Contains(SafetyDisclaimers.GetPediatricBadge(locale), clinTurn.Advice.DisclaimerText, StringComparison.Ordinal);

        TrainerExecutionScope baseExec = adultTrainerBase.ExecutionScope;
        var trainerScope = new SqliteTrainerPatientScope(
            new TrainerExecutionScope(
                baseExec.UserId,
                baseExec.PatientId,
                baseExec.Relationship,
                baseExec.TelegramChatId,
                baseExec.MessageThreadId,
                baseExec.DateOfBirth,
                baseExec.SexAtBirth,
                locale,
                baseExec.IsDemographicsConfirmed),
            factory,
            _workspace.Clock);
        PersonalTrainerTurnResultDto trnTurn = await trainerOrchestrator.ExecuteTurnAsync(trainerScope, trainerPrompt, ct: ct).ConfigureAwait(false);
        Assert.True(trnTurn.SafetyVerdict.IsApproved, $"Trainer turn for '{locale}' blocked: {string.Join("; ", trnTurn.SafetyVerdict.Defects.Select(static d => d.DefectCode))}");
        Assert.False(trnTurn.UsedDeterministicSafeFallback);
        Assert.Equal(locale, trnTurn.DetectedLocale);
        Assert.NotNull(trnTurn.SavedRoutine);
    }
}
