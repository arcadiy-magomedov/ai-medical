using System.Text.Json;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Migrations;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using AiMedical.Storage.Security;
using Xunit;
using static AiMedical.UnitTests.TestDoubles;

namespace AiMedical.UnitTests;

public sealed partial class TelegramBotEndToEndEvaluationTests
{
    [Theory]
    [InlineData("verified")]
    [InlineData("quarantined")]
    [InlineData("failed")]
    public async Task PdfBurst_AcknowledgesOnceBeforeDownloadsFinish_AndNeverAnswersFromPartialResults_Async(string outcome)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keys = new VaultKeyManager(_workspace.CreateChildDirectory("pdf-burst"));
        var factory = new SqlCipherConnectionFactory(keys);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        using var graph = new DisposableHostGraph(keys, factory, _workspace.Clock, agentTransport: new ScriptedCopilotAgentTransport(AnswerFromBothPdfsAsync));
        _ = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);
        RegisterBurstPdf(graph.Transport, "first", -30, "84", child: false);
        if (outcome is not "failed")
        {
            RegisterBurstPdf(graph.Transport, "second", -7, "92", child: outcome is "quarantined");
        }

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var acknowledged = new TaskCompletionSource<SentBotTextRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        graph.Transport.BeforeDownloadAsync = (_, token) => release.Task.WaitAsync(token);
        graph.Transport.OnTextSent = sent =>
        {
            if (sent.Text.StartsWith("I've got your question.", StringComparison.Ordinal))
            {
                acknowledged.TrySetResult(sent);
            }
        };
        Task first = graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(40, 7001L, true, 7001L,
            DocumentAttachment: new BotDocumentAttachment("first", "first.pdf", "application/pdf")), ct);
        Task second = graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(41, 7001L, true, 7001L,
            DocumentAttachment: new BotDocumentAttachment("second", "second.pdf", "application/pdf")), ct);
        var question = new BotInboundUpdate(42, 7001L, true, 7001L, 0, "What changed between these reports?");
        Task answer = graph.Dispatcher.DispatchUpdateAsync(question, ct);
        try
        {
            var receipt = await acknowledged.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(true);
            Assert.True(receipt.ProtectContent);
            Assert.Contains("PDF", receipt.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Jan", receipt.Text, StringComparison.Ordinal);
            Assert.False(answer.IsCompleted);
            Assert.Empty(graph.AgentTransport.CapturedRequests);
            await graph.Dispatcher.DispatchUpdateAsync(question, ct).ConfigureAwait(true);
            _workspace.Clock.Advance(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(first, second, answer).WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(true);
        }

        Assert.Single(graph.Transport.SentTexts, static s => s.Text.StartsWith("I've got your question.", StringComparison.Ordinal));
        await AssertPdfQuestionOutcomeAsync(graph, outcome, ct).ConfigureAwait(true);
    }

    private void RegisterBurstPdf(FakeTelegramBotTransport transport, string id, int days, string value, bool child)
    {
        var spec = new SyntheticClinicalPdfSpec("en-US", child ? "Eva Nováková" : "Jan Novák",
            child ? new DateOnly(2019, 8, 20) : new DateOnly(1984, 5, 12), null, "Synthetic Lab", _workspace.Clock.GetUtcNow().AddDays(days),
            [new SyntheticLabPdfRowSpec("Creatinine", value, "umol/L", "62 - 106")]);
        transport.RegisterDownloadableFile(id, SyntheticClinicalPdfGenerator.GeneratePdfBytes(spec));
    }

    [Fact]
    public async Task PdfBurst_UrgentSymptomsGetImmediateWarning_NotAnInstructionToWait_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keys = new VaultKeyManager(_workspace.CreateChildDirectory("pdf-emergency"));
        var factory = new SqlCipherConnectionFactory(keys);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        using var graph = new DisposableHostGraph(keys, factory, _workspace.Clock);
        _ = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);
        RegisterBurstPdf(graph.Transport, "first", -7, "84", child: false);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warning = new TaskCompletionSource<SentBotTextRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        graph.Transport.BeforeDownloadAsync = (_, token) => release.Task.WaitAsync(token);
        graph.Transport.OnTextSent = sent => warning.TrySetResult(sent);
        Task upload = graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(40, 7001L, true, 7001L,
            DocumentAttachment: new BotDocumentAttachment("first", "first.pdf", "application/pdf")), ct);
        Task question = graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(41, 7001L, true, 7001L, 0, "I have chest pain now."), ct);
        try
        {
            var early = await warning.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(true);
            Assert.Contains("URGENT MEDICAL ESCALATION", early.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("PDF", early.Text, StringComparison.Ordinal);
            Assert.False(upload.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(upload, question).WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(true);
        }

        Assert.Empty(graph.AgentTransport.CapturedRequests);
    }

    private static async Task<object> AnswerFromBothPdfsAsync(AgentTurnRequest request, CancellationToken ct)
    {
        Assert.Equal(AgentRoleKind.ClinicalConsultation, request.Role);
        JsonElement[]? docs = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement[]>(
            request, "query_clinical_documents", ct: ct).ConfigureAwait(false);
        Assert.NotNull(docs);
        Assert.Equal(2, docs.Length);
        string[] ids = [.. docs.Select(static d => d.GetProperty("documentRid").GetString()!)];
        foreach (string id in ids)
        {
            Assert.Contains(id[4..], request.ScrubbedUserPrompt, StringComparison.Ordinal);
        }

        return new GroundedClinicalAdviceDto("en", false, null,
            [new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Summary, ClinicalClaimKind.PatientObservation,
                "Creatinine changed from 84 to 92 umol/L.", [], ids, [])], [], SafetyDisclaimers.GetClinicalDisclaimer("en"));
    }

    private async Task AssertPdfQuestionOutcomeAsync(DisposableHostGraph graph, string outcome, CancellationToken ct)
    {
        var events = await graph.ControlRepo.ListTelemetryEventsSinceAsync(_workspace.Clock.GetUtcNow().AddHours(-1), ct).ConfigureAwait(false);
        var deliveries = events.Where(static e => string.Equals(e.MetricName, AiMedicalTelemetry.TelegramFirstReplyMsMetric, StringComparison.Ordinal));
        string last = graph.Transport.SentTexts[^1].Text;
        if (outcome is "verified")
        {
            Assert.Single(graph.AgentTransport.CapturedRequests);
            Assert.Contains("84 to 92 umol/L", last, StringComparison.Ordinal);
            Assert.Equal(10000, Assert.Single(deliveries).DurationMs);
        }
        else
        {
            Assert.Empty(graph.AgentTransport.CapturedRequests);
            Assert.Empty(deliveries);
            Assert.Contains(outcome is "quarantined" ? "confirmation" : "couldn't read all", last, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Dialogue_DeliversWhileProgressIsBlocked_AndTimesOnlyTheActualAnswer_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keyManager = new VaultKeyManager(_workspace.CreateChildDirectory("slow-indicators"));
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, agentTransport: new ScriptedCopilotAgentTransport(
            (_, _) =>
            {
                _workspace.Clock.Advance(TimeSpan.FromMilliseconds(125));
                return Task.FromResult<object>(new ClinicalDialogueDecisionDto(false, "When did it start?", ["report:current"]));
            }));
        _ = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);
        graph.Transport.WaitForProgressAsync = static token => Task.Delay(Timeout.InfiniteTimeSpan, token);
        graph.Transport.OnTextSent = _ => _workspace.Clock.Advance(TimeSpan.FromMilliseconds(70));
        DateTimeOffset start = _workspace.Clock.GetUtcNow();
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(120, 7001L, true, 7001L, 0, "My ankle hurts."), ct)
            .WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(true);
        Assert.StartsWith("When did it start?", Assert.Single(graph.Transport.SentRichMessages).Text, StringComparison.Ordinal);
        Assert.True(Assert.Single(graph.Transport.SentDrafts).CanStop);
        var events = await new SqliteControlPlaneRepository(factory).ListTelemetryEventsSinceAsync(start, ct).ConfigureAwait(true);
        var reply = Assert.Single(events, static e => string.Equals(e.MetricName, AiMedicalTelemetry.TelegramFirstReplyMsMetric, StringComparison.Ordinal));
        Assert.Equal("dialogue", Assert.Single(reply.Tags).Value);
        Assert.Equal(195, reply.DurationMs);
    }

    [Fact]
    public async Task StandaloneGreetingsAndThanksReplyLocally_WithoutSwallowingUrgentSymptoms_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keyManager = new VaultKeyManager(_workspace.CreateChildDirectory("social-chat"));
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock);
        _ = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(20, 7001L, true, 7001L, 0, "Hello!"), ct).ConfigureAwait(true);
        Assert.Contains("help", graph.Transport.SentTexts[^1].Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Clinical Notice", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(21, 7001L, true, 7001L, 0, "Спасибо!"), ct).ConfigureAwait(true);
        Assert.Contains("Пожалуйста", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        Assert.Empty(graph.AgentTransport.CapturedRequests);
        Assert.Empty(graph.Transport.SentDrafts);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(22, 7001L, true, 7001L, 0, "Hi, I have crushing chest pain right now"), ct).ConfigureAwait(true);
        Assert.Contains("URGENT MEDICAL ESCALATION", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        Assert.Empty(graph.AgentTransport.CapturedRequests);
    }

    [Fact]
    public async Task Dialogue_RecallsPatientReportsAcrossRestart_ButNotOtherFamilyMembersOrIdentifiers_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keyManager = new VaultKeyManager(_workspace.CreateChildDirectory("clinical-follow-ups"));
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        Guid self;
        Guid child;
        using (var first = new DisposableHostGraph(keyManager, factory, _workspace.Clock, agentTransport: new ScriptedCopilotAgentTransport(RecordHeadacheAsync)))
        {
            (_, self, child) = await ProvisionSingleChatHouseholdAsync(first).ConfigureAwait(true);
            await first.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(20, 7001L, true, 7001L, 0,
                "My afternoon headaches are back."), ct).ConfigureAwait(true);
            Assert.Single(first.AgentTransport.CapturedRequests);
            Assert.StartsWith("When did they return?", first.Transport.SentRichMessages[^1].Text, StringComparison.Ordinal);
        }

        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock,
            agentTransport: new ScriptedCopilotAgentTransport(static (_, _) =>
                Task.FromResult<object>(new ClinicalDialogueDecisionDto(false, "Does it happen every day?", ["report:current"]))));
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(21, 7001L, true, 7001L, 0,
            "Yesterday. Jan Novák, jan@example.org."), ct).ConfigureAwait(true);
        string secondPrompt = Assert.Single(graph.AgentTransport.CapturedRequests).ScrubbedUserPrompt;
        Assert.Contains("When did they return?", secondPrompt, StringComparison.Ordinal);
        Assert.Contains("report:1", secondPrompt, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(22, 7001L, true, 7001L, 0,
            CallbackQueryId: "child", CallbackData: $"pat:sel:{UuidV7.FormatCanonical(child)}"), ct).ConfigureAwait(true);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(23, 7001L, true, 7001L, 0, "My ankle hurts."), ct).ConfigureAwait(true);
        Assert.DoesNotContain("afternoon headaches", graph.AgentTransport.CapturedRequests[^1].ScrubbedUserPrompt, StringComparison.Ordinal);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(24, 7001L, true, 7001L, 0,
            CallbackQueryId: "self", CallbackData: $"pat:sel:{UuidV7.FormatCanonical(self)}"), ct).ConfigureAwait(true);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(25, 7001L, true, 7001L, 0, "Only after lunch."), ct).ConfigureAwait(true);
        Assert.Equal(3, graph.AgentTransport.CapturedRequests.Count);
        string followUp = graph.AgentTransport.CapturedRequests[^1].ScrubbedUserPrompt;
        Assert.Contains("afternoon headaches", followUp, StringComparison.Ordinal);
        Assert.Contains("Yesterday", followUp, StringComparison.Ordinal);
        Assert.Contains("UserMessage: Only after lunch.", followUp, StringComparison.Ordinal);
        Assert.DoesNotContain("ankle", followUp, StringComparison.Ordinal);
        Assert.DoesNotContain("Novák", followUp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("jan@example.org", followUp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Clinical Notice", followUp, StringComparison.Ordinal);
        Assert.Empty(graph.EvidenceProvider.CapturedQueries);
    }

    private static async Task<object> RecordHeadacheAsync(AgentTurnRequest request, CancellationToken ct)
    {
        Assert.Equal(AgentRoleKind.ClinicalDialogue, request.Role);
        var report = new JournalRawEntryCandidate("My afternoon headaches are back.", "symptom", "headaches");
        var args = new Dictionary<string, object?>(StringComparer.Ordinal) { ["entry"] = report with { Quote = "I feel dizzy." } };
        JsonElement rejected = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(request, "remember_patient_report", args, ct).ConfigureAwait(false);
        Assert.False(rejected.GetProperty("accepted").GetBoolean());
        args["entry"] = report;
        JsonElement accepted = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(request, "remember_patient_report", args, ct).ConfigureAwait(false);
        Assert.True(accepted.GetProperty("accepted").GetBoolean());
        return new ClinicalDialogueDecisionDto(false, "When did they return?", ["report:current"]);
    }

    [Fact]
    public async Task Dialogue_DeliversClarificationBeforePrivateReview_ThenUsesOnlyFreshApprovedPlan_Async()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keyManager = new VaultKeyManager(_workspace.CreateChildDirectory("private-management"));
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        StaticBiomedicalEvidenceProvider evidence = CreateHeadacheEvidence();
        using var transport = new ScriptedCopilotAgentTransport(async (req, token) =>
        {
            if (req.Role == AgentRoleKind.ClinicalConsultation)
            {
                return await BuildManagementPlanAsync(req, evidence, token).ConfigureAwait(false);
            }

            return req.ScrubbedUserPrompt.TrimEnd().EndsWith("after lunch.", StringComparison.Ordinal)
                ? new ClinicalDialogueDecisionDto(false, "When did this start?", ["report:current"], PrepareReview: true)
                : new ClinicalDialogueDecisionDto(false, "Does it happen on weekends too?", ["report:current"]);
        });
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidence, agentTransport: transport);
        _ = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(30, 7001L, true, 7001L, 0, "I get headaches after lunch."), ct).ConfigureAwait(true);
        Assert.Equal(AgentRoleKind.ClinicalDialogue, Assert.Single(transport.CapturedRequests).Role);
        Assert.StartsWith("When did this start?", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        Assert.Empty(evidence.CapturedQueries);
        int beforeSweep = graph.Transport.TotalOutboundInteractions;

        Assert.Equal(1, await graph.Dispatcher.RecoverPendingInboxAndJobsAsync(ct).ConfigureAwait(true));
        AgentTurnRequest review = transport.CapturedRequests[1];
        Assert.Equal(AgentRoleKind.ClinicalConsultation, review.Role);
        Assert.Null(review.ElicitationBridge);
        Assert.DoesNotContain(review.AllowedTools, static tool => tool.Name is "update_patient_demographics" or "remember_patient_report" or "present_intake_form");
        Assert.Single(evidence.CapturedQueries);
        Assert.Equal(beforeSweep, graph.Transport.TotalOutboundInteractions);
        Assert.Equal(0, await graph.Dispatcher.RecoverPendingInboxAndJobsAsync(ct).ConfigureAwait(true));

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(31, 7001L, true, 7001L, 0, "Three days ago."), ct).ConfigureAwait(true);
        Assert.Contains("Previous working plan", transport.CapturedRequests[^1].ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains("tension headache", transport.CapturedRequests[^1].ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("tension headache", graph.Transport.SentTexts[^1].Text, StringComparison.Ordinal);
        _workspace.Clock.Advance(TimeSpan.FromHours(25));
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(32, 7001L, true, 7001L, 0, "Not on weekends."), ct).ConfigureAwait(true);
        Assert.DoesNotContain("Previous working plan", transport.CapturedRequests[^1].ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Contains("Three days ago.", transport.CapturedRequests[^1].ScrubbedUserPrompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Dialogue_LateReviewSurvivesQuickFollowUpOnlyForUnchangedConcernAndRecords_Async(bool changeConcern, bool changeRecord)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keyManager = new VaultKeyManager(_workspace.CreateChildDirectory("late-review"));
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        StaticBiomedicalEvidenceProvider evidence = CreateHeadacheEvidence();
        using var transport = new ScriptedCopilotAgentTransport(async (req, token) =>
        {
            if (req.Role == AgentRoleKind.ClinicalConsultation)
            {
                return await BuildManagementPlanAsync(req, evidence, token).ConfigureAwait(false);
            }

            return req.ScrubbedUserPrompt.TrimEnd().EndsWith("after lunch.", StringComparison.Ordinal)
                ? new ClinicalDialogueDecisionDto(false, "When did this start?", ["report:current"], PrepareReview: true)
                : new ClinicalDialogueDecisionDto(false, "Is it constant?", ["report:current"], NewConcern: changeConcern);
        });
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidence, agentTransport: transport);
        (Guid user, Guid self, _) = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);
        Task wake = graph.Dispatcher.WaitForJobOrSweepAsync(TimeSpan.FromSeconds(15), ct);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(30, 7001L, true, 7001L, 0, "I get headaches after lunch."), ct).ConfigureAwait(true);
        await wake.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(true);
        string second = changeConcern ? "A different problem: my foot hurts." : "Three days ago.";
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(31, 7001L, true, 7001L, 0, second), ct).ConfigureAwait(true);
        Assert.All(transport.CapturedRequests, static r => Assert.Equal(AgentRoleKind.ClinicalDialogue, r.Role));
        Assert.DoesNotContain("Previous working plan", transport.CapturedRequests[^1].ScrubbedUserPrompt, StringComparison.Ordinal);
        Assert.Equal(1, await graph.Dispatcher.RecoverPendingInboxAndJobsAsync(ct).ConfigureAwait(true));
        if (changeRecord)
        {
            PatientProfile? profile = await graph.VaultRepo.GetPatientByIdAsync(user, self, ct).ConfigureAwait(true);
            Assert.NotNull(profile);
            _ = await graph.VaultRepo.UpsertPatientProfileAsync(user, profile with { KnownAllergies = ["synthetic allergen"] }, ct).ConfigureAwait(true);
        }

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(32, 7001L, true, 7001L, 0, "Not always."), ct).ConfigureAwait(true);
        string prompt = transport.CapturedRequests[^1].ScrubbedUserPrompt;
        Assert.Equal(!changeConcern && !changeRecord, prompt.Contains("tension headache", StringComparison.Ordinal));
        Assert.Contains(second, prompt, StringComparison.Ordinal);
        Assert.Equal(3, graph.Transport.SentRichMessages.Count);
        Assert.DoesNotContain(graph.Transport.SentRichMessages, static m => m.Text.Contains("tension headache", StringComparison.Ordinal));
        Assert.Equal(0, await graph.Dispatcher.RecoverPendingInboxAndJobsAsync(ct).ConfigureAwait(true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dialogue_EscalatesInsteadOfSendingUnverifiedAdvice_AndReservesBreakdownForExplicitRequests_Async(bool askForReview)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var keyManager = new VaultKeyManager(_workspace.CreateChildDirectory("review-routing"));
        var factory = new SqlCipherConnectionFactory(keyManager);
        await ControlPlaneSchemaMigrator.MigrateAsync(factory, _workspace.Clock, ct).ConfigureAwait(true);
        StaticBiomedicalEvidenceProvider evidence = CreateHeadacheEvidence();
        using var transport = new ScriptedCopilotAgentTransport(async (req, token) =>
        {
            if (req.Role == AgentRoleKind.ClinicalDialogue)
            {
                return new ClinicalDialogueDecisionDto(askForReview, "This is an unverified conclusion.", ["obs:unknown"]);
            }

            return await BuildManagementPlanAsync(req, evidence, token).ConfigureAwait(false);
        });
        using var graph = new DisposableHostGraph(keyManager, factory, _workspace.Clock, evidenceProvider: evidence, agentTransport: transport);
        _ = await ProvisionSingleChatHouseholdAsync(graph).ConfigureAwait(true);
        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(30, 7001L, true, 7001L, 0, "I have a headache again."), ct).ConfigureAwait(true);
        Assert.Equal([AgentRoleKind.ClinicalDialogue, AgentRoleKind.ClinicalConsultation], transport.CapturedRequests.Select(static r => r.Role));
        string text = Assert.Single(graph.Transport.SentRichMessages).Text;
        Assert.StartsWith("Let's look at when the headaches happen.", text, StringComparison.Ordinal);
        Assert.Contains("sudden severe headache", text, StringComparison.Ordinal);
        Assert.DoesNotContain("unverified conclusion", text, StringComparison.Ordinal);
        Assert.DoesNotContain("tension headache", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Follow-up Questions", text, StringComparison.Ordinal);
        Assert.DoesNotContain("How long", text, StringComparison.Ordinal);
        var events = await graph.ControlRepo.ListTelemetryEventsSinceAsync(_workspace.Clock.GetUtcNow().AddHours(-1), ct).ConfigureAwait(true);
        var delivered = Assert.Single(events, static e => string.Equals(e.MetricName, AiMedicalTelemetry.TelegramFirstReplyMsMetric, StringComparison.Ordinal));
        Assert.Equal("clinical_review", delivered.Tags["route"]);

        await graph.Dispatcher.DispatchUpdateAsync(new BotInboundUpdate(31, 7001L, true, 7001L, 0, "Give me a detailed breakdown."), ct).ConfigureAwait(true);
        Assert.Equal(3, transport.CapturedRequests.Count);
        Assert.Equal(AgentRoleKind.ClinicalConsultation, transport.CapturedRequests[^1].Role);
        Assert.Contains("tension headache", graph.Transport.SentRichMessages[^1].Text, StringComparison.Ordinal);
        Assert.Contains("How long", graph.Transport.SentRichMessages[^1].Text, StringComparison.Ordinal);
    }

    private StaticBiomedicalEvidenceProvider CreateHeadacheEvidence() =>
        new(_workspace.Clock, chunks:
        [
            StaticBiomedicalEvidenceProvider.CreateVerifiedChunk(
                EvidenceTier.PracticeGuideline, "Synthetic", "test-headache", "Headache history", 2026, "History and safety",
                "Consider timing and duration for a possible tension headache. A sudden severe headache warrants urgent care.", _workspace.Clock.GetUtcNow()),
        ]);

    private static async Task<GroundedClinicalAdviceDto> BuildManagementPlanAsync(
        AgentTurnRequest request, StaticBiomedicalEvidenceProvider evidence, CancellationToken ct)
    {
        _ = await ScriptedCopilotAgentTransport.InvokeAllowedToolAsync<JsonElement>(request, "search_biomedical_evidence",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["canonicalEnglishQuery"] = "headache clinical guideline",
                ["loincCodes"] = null,
                ["rxCuis"] = null,
                ["maxChunks"] = 1,
            }, ct).ConfigureAwait(false);
        Guid evidenceId = evidence.ConfiguredChunks[0].ChunkId;
        return new GroundedClinicalAdviceDto(
            "en", false, null,
            [
                new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Summary, ClinicalClaimKind.PatientObservation,
                    "Let's look at when the headaches happen.", [], ["report:current"], []),
                new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.Differentials, ClinicalClaimKind.ClinicalInterpretation,
                    "A tension headache is a possibility, not a diagnosis.", [], [], [evidenceId]),
                new ClinicalClaimDto(UuidV7.NewUuidV7(), ClinicalAdviceSection.ActionPlan, ClinicalClaimKind.InterferenceOrSafety,
                    "Seek urgent care for a sudden severe headache.", [], [], [evidenceId]),
            ],
            ["Where does it hurt?", "How long does it last?"], SafetyDisclaimers.GetClinicalDisclaimer("en"));
    }
}
