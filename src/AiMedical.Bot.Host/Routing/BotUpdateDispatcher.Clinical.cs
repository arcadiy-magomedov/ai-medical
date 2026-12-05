using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Bot.Host.Jobs;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Jobs;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Standardization;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;
using Microsoft.Data.Sqlite;
using static AiMedical.Bot.Host.Routing.BotSessionStateStore;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private static ReadOnlySpan<byte> PdfMagic => "%PDF-"u8;
    private static ReadOnlySpan<byte> PngMagic => [0x89, 0x50, 0x4E, 0x47];
    private static ReadOnlySpan<byte> JpegMagic => [0xFF, 0xD8, 0xFF];
    private static ReadOnlySpan<byte> RiffMagic => "RIFF"u8;
    private static ReadOnlySpan<byte> TiffLeMagic => [0x49, 0x49, 0x2A, 0x00];
    private static ReadOnlySpan<byte> TiffBeMagic => [0x4D, 0x4D, 0x00, 0x2A];

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal clinical turn router binding verified patient, route, persona, locale, and timestamp.")]
    private async Task HandleClinicalTopicTurnAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        TopicPatientRouteRecord activeRoute,
        SpecialistPersonaKind activePersona,
        string detectedLocale,
        string trimmedText,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SqlitePatientClinicalScope clinicalScope = CreateClinicalScope(
            account.UserId,
            activePatient,
            update.ChatId,
            activeRoute.MessageThreadId,
            detectedLocale);

        if (update.DocumentAttachment is not null)
        {
            await HandleClinicalDocumentUploadAsync(update, senderUserId, account, activePatient, clinicalScope, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        if (BotNaturalIntentRouter.TryGetChartQuery(trimmedText, out string chartQuery))
        {
            await RenderAndSendClinicalBiomarkerChartAsync(update.ChatId, activeRoute.MessageThreadId, activePatient, clinicalScope, chartQuery, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        if (StartsWithCommand(trimmedText, "/trainer"))
        {
            await SendTrainerCommandInClinicalTopicHintAsync(update.ChatId, activeRoute.MessageThreadId, detectedLocale, ct)
                .ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(trimmedText))
        {
            Guid? persistedRouteId = update.DedicatedBotPersona is null && activeRoute.MessageThreadId > 0
                ? activeRoute.RouteId
                : null;
            await RunSpecialtyClinicalTurnAsync(
                update.ChatId,
                activeRoute.MessageThreadId,
                senderUserId,
                account.UserId,
                activePatient,
                activePersona,
                trimmedText,
                detectedLocale,
                nowUtc,
                ct,
                sourceUpdateId: update.UpdateId,
                routeId: persistedRouteId).ConfigureAwait(false);
        }
    }

    private SqlitePatientClinicalScope CreateClinicalScope(
        Guid userId,
        PatientProfile patient,
        long chatId,
        int messageThreadId,
        string detectedLocale)
    {
        PatientExecutionScope executionScope = new(
            userId: userId,
            patientId: patient.PatientId,
            relationship: patient.Relationship,
            telegramChatId: chatId,
            messageThreadId: messageThreadId,
            dateOfBirth: patient.DateOfBirth,
            sexAtBirth: patient.SexAtBirth,
            detectedTurnLanguage: detectedLocale,
            isDemographicsConfirmed: patient.IsDemographicsConfirmed);
        return new SqlitePatientClinicalScope(executionScope, _connectionFactory, _timeProvider);
    }

    private Task<int> SendTrainerCommandInClinicalTopicHintAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string hint = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Опишите цель или тренировку обычным сообщением — я направлю запрос персональному тренеру.",
            LanguageMirroringService.CzechLocale => "Popište svůj cíl nebo trénink běžnou zprávou — předám požadavek osobnímu trenérovi.",
            _ => "Describe your goal or workout in an ordinary message and I will route it to the Personal Trainer.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, hint, ct: ct);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal clinical/specialty turn helper binding verified thread, patient, persona, streaming draft, and local consultation hub.")]
    private async Task RunSpecialtyClinicalTurnAsync(
        long chatId,
        int threadId,
        long senderUserId,
        Guid userId,
        PatientProfile activePatient,
        SpecialistPersonaKind activePersona,
        string trimmedText,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct,
        long sourceUpdateId = 0L,
        Guid? routeId = null,
        IReadOnlyList<AgentImageAttachment>? imageAttachments = null,
        EncryptedBlobDescriptor? attachedBlob = null,
        string? attachedBlobMimeType = null)
    {
        SqlitePatientClinicalScope clinicalScope = CreateClinicalScope(userId, activePatient, chatId, threadId, detectedLocale);
        DraftStreamSession draft = await _draftCoordinator
            .StartDraftSessionAsync(ActiveTransport, chatId, threadId, ct)
            .ConfigureAwait(false);
        await using (draft.ConfigureAwait(false))
        {
            TypingIndicatorLease typing = await StartTypingPulseAsync(chatId, threadId, draft.TurnToken).ConfigureAwait(false);
            await using (typing.ConfigureAwait(false))
            {
                try
                {
                    await ExecuteStreamedClinicalTurnCoreAsync(
                        chatId,
                        threadId,
                        senderUserId,
                        userId,
                        activePatient,
                        clinicalScope,
                        activePersona,
                        trimmedText,
                        detectedLocale,
                        nowUtc,
                        draft,
                        sourceUpdateId,
                        routeId,
                        imageAttachments,
                        attachedBlob,
                        attachedBlobMimeType).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (draft.WasStoppedByUser && !ct.IsCancellationRequested)
                {
                    _ = await _jobRepository
                        .CancelActiveJobsInThreadAsync(userId, chatId, threadId, _timeProvider.GetUtcNow(), ct)
                        .ConfigureAwait(false);
                    _ = await ActiveTransport
                        .SendTextMessageAsync(chatId, threadId, FormatGenerationStoppedNotice(detectedLocale), protectContent: true, ct: ct)
                        .ConfigureAwait(false);
                }
            }
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Streams live progress drafts, runs local specialist consultations, and persists rich clinical guidance via durable outbox.")]
    private async Task ExecuteStreamedClinicalTurnCoreAsync(
        long chatId,
        int threadId,
        long senderUserId,
        Guid userId,
        PatientProfile activePatient,
        SqlitePatientClinicalScope clinicalScope,
        SpecialistPersonaKind activePersona,
        string trimmedText,
        string detectedLocale,
        DateTimeOffset nowUtc,
        DraftStreamSession draft,
        long sourceUpdateId,
        Guid? routeId,
        IReadOnlyList<AgentImageAttachment>? imageAttachments = null,
        EncryptedBlobDescriptor? attachedBlob = null,
        string? attachedBlobMimeType = null)
    {
        CancellationToken turnCt = draft.TurnToken;
        TopicPurpose purpose = SpecialistPersonaRegistry.GetByPersona(activePersona).Purpose;
        DurableTurnEnvelope envelope = new(
            SourceUpdateId: sourceUpdateId,
            UserId: userId,
            PatientId: activePatient.PatientId,
            SenderUserId: senderUserId,
            TelegramChatId: chatId,
            MessageThreadId: threadId,
            RouteId: routeId,
            TopicPurpose: purpose,
            ActivePersona: activePersona,
            DetectedLocale: detectedLocale,
            PromptText: trimmedText,
            ForceTrainerOrchestrator: false,
            ReceivedAtUtc: nowUtc,
            AttachedBlobId: attachedBlob?.BlobId,
            AttachedBlobSha256Hex: attachedBlob?.PlaintextSha256Hex,
            AttachedBlobMimeType: attachedBlobMimeType);

        BackgroundJobRecord? claimedJob = await AcceptRelayAndClaimLiveTurnJobAsync(envelope, BackgroundJobKind.ClinicalConsultation, turnCt)
            .ConfigureAwait(false);
        if (claimedJob is null)
        {
            return;
        }

        IReadOnlySet<string> knownPatientNames = await ResolveKnownPatientNamesAsync(userId, activePatient, turnCt).ConfigureAwait(false);
        ExactClinicalAge initialAge = activePatient.GetCurrentAge(_timeProvider);
        string headerLine = BotLocalizedTextCatalog.FormatPatientContextHeader(detectedLocale, activePatient, initialAge, TopicPurpose.Clinical);
        IElicitationBridge elicitationBridge = _elicitationCoordinator.CreateScopedBridge(ActiveTransport, chatId, threadId, senderUserId, headerLine);
        LocalPersonaConsultationHub consultationHub = await CreateConsultationHubAsync(
            userId, activePatient, chatId, threadId, detectedLocale, knownPatientNames, draft, turnCt).ConfigureAwait(false);

        ClinicalTurnResultDto turnResult = await _clinicalOrchestrator
            .ExecuteTurnAsync(clinicalScope, trimmedText, elicitationBridge, knownPatientNames, activePersona, consultationHub, draft, imageAttachments, turnCt)
            .ConfigureAwait(false);

        PatientProfile latestPatient = await clinicalScope.GetPatientProfileAsync(turnCt).ConfigureAwait(false);
        await DeliverClinicalTurnAndReferralsAsync(
            chatId,
            threadId,
            senderUserId,
            userId,
            claimedJob,
            activePersona,
            latestPatient,
            turnResult,
            consultationHub.CompletedConsultations,
            detectedLocale,
            draft,
            turnCt).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Formats verified clinical card, commits outbox, and dispatches installed specialist referral turns.")]
    private async Task DeliverClinicalTurnAndReferralsAsync(
        long chatId,
        int threadId,
        long senderUserId,
        Guid userId,
        BackgroundJobRecord claimedJob,
        SpecialistPersonaKind activePersona,
        PatientProfile latestPatient,
        ClinicalTurnResultDto turnResult,
        IReadOnlyList<SpecialistConsultationRecord> consultations,
        string detectedLocale,
        DraftStreamSession draft,
        CancellationToken turnCt)
    {
        ExactClinicalAge latestAge = latestPatient.GetCurrentAge(_timeProvider);
        bool canRouteForumTopics = _activeTransportOverride.Value is null;
        (Dictionary<string, int> routedThreads, List<(SpecialistPersonaDescriptor Descriptor, int ThreadId, TopicPatientRouteRecord Route, SpecialistReferralDto Referral)> pendingInstalledReferrals) =
            await PrepareSpecialistReferralsPreDeliveryAsync(
                activePersona,
                turnResult.Advice.SpecialistReferrals,
                chatId,
                threadId,
                senderUserId,
                userId,
                latestPatient,
                detectedLocale,
                canRouteForumTopics,
                turnCt).ConfigureAwait(false);

        string formattedMarkdown = RichMessageFormatter.FormatClinicalTurnMarkdown(
            activePersona, latestPatient, latestAge, turnResult, consultations, detectedLocale, routedThreads);

        string[] chartLoincCodes = turnResult.Advice.RequestedCharts?
            .Select(static c => c.LoincCode?.Value)
            .OfType<string>()
            .Where(static v => !string.IsNullOrWhiteSpace(v))
            .ToArray() ?? [];

        _ = await StageAndDeliverOutboxAsync(
            userId,
            claimedJob,
            new DurableOutboxPayload(formattedMarkdown, chartLoincCodes),
            draft,
            turnCt).ConfigureAwait(false);

        if (pendingInstalledReferrals.Count > 0)
        {
            await ExecuteInstalledSpecialistReferralTurnsAsync(
                chatId,
                senderUserId,
                userId,
                latestPatient,
                detectedLocale,
                pendingInstalledReferrals,
                turnCt).ConfigureAwait(false);
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal upload pipeline binding verified account, patient, scope, and timestamp.")]
    private async Task HandleClinicalDocumentUploadAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        SqlitePatientClinicalScope clinicalScope,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        BotDocumentAttachment attachment = update.DocumentAttachment!;
        if (attachment.FileSizeBytes is long reportedSize && reportedSize > AesGcmEncryptedBlobStore.MaxPlaintextBlobBytes)
        {
            await SendUploadSizeExceededReplyAsync(update.ChatId, update.MessageThreadId, detectedLocale, ct).ConfigureAwait(false);
            return;
        }

        TypingIndicatorLease typing = await StartTypingPulseAsync(update.ChatId, update.MessageThreadId, ct).ConfigureAwait(false);
        await using (typing.ConfigureAwait(false))
        {
            byte[] rawBytes = await _transport
                .DownloadFileToMemoryAsync(attachment.FileId, AesGcmEncryptedBlobStore.MaxPlaintextBlobBytes, ct)
                .ConfigureAwait(false);

            try
            {
                await ProcessDownloadedAttachmentInMemoryAsync(update, senderUserId, account, activePatient, clinicalScope, attachment, rawBytes, detectedLocale, nowUtc, ct)
                    .ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(rawBytes);
            }
        }
    }

    private Task<int> SendUploadSizeExceededReplyAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string tooLarge = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Файл превышает лимит Telegram Bot API (20 МБ). Пожалуйста, загрузите цифровой PDF меньшего размера.",
            LanguageMirroringService.CzechLocale => "Soubor překračuje limit Telegram Bot API (20 MB). Nahrajte prosím menší digitální PDF.",
            _ => "File exceeds the 20 MB Telegram Bot API limit. Please upload a smaller digital PDF.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, tooLarge, ct: ct);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal in-memory PDF/image extraction and identity guard pipeline.")]
    private async Task ProcessDownloadedAttachmentInMemoryAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        SqlitePatientClinicalScope clinicalScope,
        BotDocumentAttachment attachment,
        byte[] rawBytes,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        long ingestStartTs = _timeProvider.GetTimestamp();
        if (!TryDetectSupportedMimeType(rawBytes, out string verifiedMimeType, out bool isPdf))
        {
            RecordUploadCompletion("unsupported_mime", "application/octet-stream", "not_evaluated", 0, ingestStartTs);
            await SendUnsupportedAttachmentReplyAsync(update.ChatId, update.MessageThreadId, detectedLocale, ct).ConfigureAwait(false);
            return;
        }

        if (!isPdf)
        {
            await HandleClinicalImageUploadAsync(
                update,
                senderUserId,
                account,
                activePatient,
                clinicalScope,
                rawBytes,
                detectedLocale,
                nowUtc,
                ingestStartTs,
                ct).ConfigureAwait(false);
            return;
        }

        string sha256Hex = Convert.ToHexStringLower(SHA256.HashData(rawBytes));
        if (await IsDuplicateDocumentAsync(clinicalScope, sha256Hex, update.ChatId, update.MessageThreadId, activePatient.DisplayName, detectedLocale, ct).ConfigureAwait(false))
        {
            RecordUploadCompletion("duplicate_skipped", verifiedMimeType, "duplicate", 0, ingestStartTs);
            return;
        }

        ExtractedClinicalPdfDocument extracted = await _pdfExtractor.ExtractAsync(rawBytes, ct).ConfigureAwait(false);
        if (await TryHandleScannedPdfVisionUploadAsync(
                update,
                senderUserId,
                account,
                activePatient,
                clinicalScope,
                attachment,
                rawBytes,
                sha256Hex,
                extracted,
                detectedLocale,
                nowUtc,
                ingestStartTs,
                ct).ConfigureAwait(false))
        {
            return;
        }

        EncryptedBlobDescriptor savedBlob = await SealRawAttachmentToVaultAsync(account.UserId, activePatient.PatientId, rawBytes, sha256Hex, nowUtc, ct)
            .ConfigureAwait(false);

        await EvaluateIdentityAndCommitOrQuarantineAsync(update, senderUserId, account, activePatient, attachment, extracted, verifiedMimeType, savedBlob, detectedLocale, nowUtc, ingestStartTs, ct)
            .ConfigureAwait(false);
    }

    private void RecordUploadCompletion(
        string route,
        string mimeType,
        string identityBranch,
        int extractedCount,
        long startTimestamp)
    {
        double durationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
        AiMedicalTelemetry.RecordDocumentIngestion(route, mimeType, durationMs);
        LogDocumentIngestionCompleted(_logger, route, mimeType, identityBranch, extractedCount, durationMs);
    }

    private static string FormatIdentityGuardBranchTag(DocumentIdentityBranch branch) =>
        branch switch
        {
            DocumentIdentityBranch.VerifiedMatch => "verified_match",
            DocumentIdentityBranch.HouseholdMemberMismatch => "sibling_or_self_match",
            DocumentIdentityBranch.UnknownPersonDobMismatch => "dob_mismatch_unknown_person",
            DocumentIdentityBranch.SameDobUnrecognizedNameVariant => "name_variant_same_dob",
            _ => "missing_header_identity",
        };

    private Task<int> SendUnsupportedAttachmentReplyAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string unsupported = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Поддерживаются только клинические документы PDF и изображения (PNG, JPEG, WebP, TIFF).",
            LanguageMirroringService.CzechLocale => "Podporovány jsou pouze klinické dokumenty PDF a snímky (PNG, JPEG, WebP, TIFF).",
            _ => "Only clinical PDF documents and images (PNG, JPEG, WebP, TIFF) are supported.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, unsupported, ct: ct);
    }

    private async Task<bool> IsDuplicateDocumentAsync(
        SqlitePatientClinicalScope clinicalScope,
        string sha256Hex,
        long chatId,
        int threadId,
        string displayName,
        string locale,
        CancellationToken ct)
    {
        IReadOnlyList<ClinicalDocumentRecord> existingDocs = await clinicalScope.GetClinicalDocumentsAsync(200, ct).ConfigureAwait(false);
        if (!existingDocs.Any(d => string.Equals(d.BlobSha256Hex, sha256Hex, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        string dupText = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => $"Этот документ уже сохранён в зашифрованной медицинской карте профиля {displayName}.",
            LanguageMirroringService.CzechLocale => $"Tento dokument je již uložen v šifrované zdravotní dokumentaci pacienta {displayName}.",
            _ => $"This document is already stored in {displayName}'s encrypted medical record.",
        };
        _ = await _transport.SendTextMessageAsync(chatId, threadId, dupText, ct: ct).ConfigureAwait(false);
        return true;
    }

    private async Task<EncryptedBlobDescriptor> SealRawAttachmentToVaultAsync(
        Guid userId,
        Guid patientId,
        byte[] rawBytes,
        string sha256Hex,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        using MemoryStream rawStream = new(rawBytes, writable: false);
        return await _blobStore.SaveEncryptedAsync(
            new SaveEncryptedBlobRequest(
                UserId: userId,
                PatientId: patientId,
                BlobId: UuidV7.NewUuidV7(nowUtc),
                ExpectedPlaintextSha256Hex: sha256Hex,
                EncryptedAtUtc: nowUtc),
            rawStream,
            ct).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal 5-branch identity router.")]
    private async Task EvaluateIdentityAndCommitOrQuarantineAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        BotDocumentAttachment attachment,
        ExtractedClinicalPdfDocument extracted,
        string verifiedMimeType,
        EncryptedBlobDescriptor savedBlob,
        string detectedLocale,
        DateTimeOffset nowUtc,
        long ingestStartTs,
        CancellationToken ct)
    {
        IReadOnlyList<PatientProfile> householdPatients = await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false);

        DocumentIdentityCheckResult identityCheck = PdfPatientIdentityEvaluator.Evaluate(
            activePatient,
            householdPatients,
            extracted.ExtractedHeaderName,
            extracted.ExtractedHeaderDateOfBirth);
        string branchTag = FormatIdentityGuardBranchTag(identityCheck.Branch);
        AiMedicalTelemetry.RecordIdentityGuardBranch(branchTag);

        string safeFilename = string.IsNullOrWhiteSpace(attachment.FileName) ? "document.pdf" : attachment.FileName.Trim();

        if (identityCheck.CanCommitDirectlyToActivePatient)
        {
            PatientProfile committedPatient = await CommitVerifiedUploadAndNotifyAsync(
                account,
                activePatient,
                update.ChatId,
                update.MessageThreadId,
                savedBlob,
                verifiedMimeType,
                safeFilename,
                extracted,
                DocumentIdentityMatchMode.ExactMatch,
                detectedLocale,
                nowUtc,
                ct,
                ingestStartTs).ConfigureAwait(false);

            string? captionQuestion = update.Text?.Trim();
            if (!string.IsNullOrWhiteSpace(captionQuestion) && !captionQuestion.StartsWith('/') && senderUserId > 0)
            {
                SpecialistPersonaKind captionPersona = update.DedicatedBotPersona ?? SpecialistPersonaKind.GeneralPhysician;
                await RunSpecialtyClinicalTurnAsync(
                    update.ChatId,
                    update.MessageThreadId,
                    senderUserId,
                    account.UserId,
                    committedPatient,
                    captionPersona,
                    captionQuestion,
                    detectedLocale,
                    nowUtc,
                    ct).ConfigureAwait(false);
            }

            return;
        }

        RecordUploadCompletion("quarantined", verifiedMimeType, branchTag, extracted.LabRows.Count, ingestStartTs);
        await QuarantineUploadAndPromptResolutionAsync(update, senderUserId, account, activePatient, householdPatients, savedBlob, verifiedMimeType, safeFilename, extracted, identityCheck, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal verified document commit and notification helper.")]
    private async Task<PatientProfile> CommitVerifiedUploadAndNotifyAsync(
        AccountRecord account,
        PatientProfile targetPatient,
        long chatId,
        int targetThreadId,
        EncryptedBlobDescriptor savedBlob,
        string mimeType,
        string originalFilename,
        ExtractedClinicalPdfDocument extracted,
        DocumentIdentityMatchMode matchMode,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct,
        long? ingestStartTs = null)
    {
        targetPatient = await UpdatePatientDemographicsOrAliasFromUploadAsync(account.UserId, targetPatient, extracted, nowUtc, ct)
            .ConfigureAwait(false);

        Guid documentId = UuidV7.NewUuidV7(nowUtc);
        IReadOnlyList<LabObservationRecord> observations = await NormalizeExtractedLabObservationsAsync(extracted, targetPatient, documentId, nowUtc, ct)
            .ConfigureAwait(false);

        IReadOnlyList<TableExtractedReadingDraft> ruleReadings = extracted.LabRows.Count == 0
            ? TableRuleExtractor.ExtractPage(extracted.RedactedFullText).Readings
            : [];
        int totalExtracted = observations.Count + ruleReadings.Count;
        ClinicalDocumentRecord documentRecord = BuildVerifiedDocumentRecord(
            documentId, targetPatient.PatientId, savedBlob, mimeType, originalFilename, extracted, totalExtracted, matchMode, nowUtc);
        await _medicalVault.CommitVerifiedDocumentWithObservationsAsync(account.UserId, documentRecord, observations, ct).ConfigureAwait(false);
        await AppendDocumentVerifiedAuditAsync(account.UserId, chatId, targetThreadId, targetPatient.PatientId, matchMode, nowUtc, ct).ConfigureAwait(false);

        if (ingestStartTs is long startTs)
        {
            RecordUploadCompletion(ruleReadings.Count > 0 ? "digital_pdf_hitl" : "digital_pdf", mimeType, "verified_match", totalExtracted, startTs);
        }

        if (ruleReadings.Count > 0)
        {
            StagedExtractionDraftRecord draft = CreateRuleTableExtractionDraft(targetPatient.PatientId, documentId, ruleReadings, nowUtc);
            await StageAndSendHitlExtractionCardAsync(account, targetPatient, chatId, targetThreadId, draft, locale, ct).ConfigureAwait(false);
            return targetPatient;
        }

        await SendVerifiedUploadSummaryAsync(targetPatient, chatId, targetThreadId, extracted, observations, locale, ct).ConfigureAwait(false);
        return targetPatient;
    }

    private async Task<PatientProfile> UpdatePatientDemographicsOrAliasFromUploadAsync(
        Guid userId,
        PatientProfile targetPatient,
        ExtractedClinicalPdfDocument extracted,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!targetPatient.IsDemographicsConfirmed && extracted.ExtractedHeaderDateOfBirth is DateOnly pdfDob)
        {
            return await _medicalVault.ConfirmPatientDemographicsFromDocumentAsync(
                userId, targetPatient.PatientId, pdfDob, extracted.ExtractedHeaderName, nowUtc, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(extracted.ExtractedHeaderName))
        {
            return await AppendVerifiedPatientAliasIfNewAsync(
                userId, targetPatient, extracted.ExtractedHeaderName, nowUtc, ct).ConfigureAwait(false);
        }

        return targetPatient;
    }

    private async Task SendVerifiedUploadSummaryAsync(
        PatientProfile patient,
        long chatId,
        int threadId,
        ExtractedClinicalPdfDocument extracted,
        IReadOnlyList<LabObservationRecord> observations,
        string locale,
        CancellationToken ct)
    {
        ExactClinicalAge age = patient.GetCurrentAge(_timeProvider);
        string summaryMarkdown = RichMessageFormatter.FormatDocumentIngestionMarkdown(patient, age, extracted, observations, locale);
        LoincCode? primaryLoinc = observations.Select(static observation => observation.LoincCode).FirstOrDefault(static code => code is not null);
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? chartButtons = primaryLoinc is null
            ? null
            : [[new BotInlineButton(TrendChartButtonLabel(locale), $"chart:{primaryLoinc.Value}")]];

        _ = await ActiveTransport.SendRichMessageAsync(
            chatId,
            threadId,
            summaryMarkdown,
            inlineKeyboard: chartButtons,
            protectContent: true,
            ct: ct).ConfigureAwait(false);
    }

    private static StagedExtractionDraftRecord CreateRuleTableExtractionDraft(
        Guid patientId,
        Guid sourceDocumentId,
        IReadOnlyList<TableExtractedReadingDraft> readings,
        DateTimeOffset nowUtc) =>
        new(
            ExtractionId: UuidV7.NewUuidV7(nowUtc),
            PatientId: patientId,
            SourceDocumentId: sourceDocumentId,
            SourceKind: "rules:table@v2",
            Status: "awaiting_user_confirmation",
            RequiresHitlConfirmation: true,
            TableReadings: readings,
            ProseFacts: [],
            CreatedAtUtc: nowUtc);

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Maps verified blob and PDF header metadata into ClinicalDocumentRecord.")]
    private static ClinicalDocumentRecord BuildVerifiedDocumentRecord(
        Guid documentId,
        Guid patientId,
        EncryptedBlobDescriptor savedBlob,
        string mimeType,
        string originalFilename,
        ExtractedClinicalPdfDocument extracted,
        int observationCount,
        DocumentIdentityMatchMode matchMode,
        DateTimeOffset nowUtc) =>
        new(
            DocumentId: documentId,
            PatientId: patientId,
            BlobId: savedBlob.BlobId,
            BlobSha256Hex: savedBlob.PlaintextSha256Hex,
            BlobRelativePath: savedBlob.BlobRelativePath,
            BlobSizeBytes: savedBlob.PlaintextSizeBytes,
            MimeType: mimeType,
            OriginalFilename: originalFilename,
            DocumentKind: observationCount > 0 ? ClinicalDocumentKind.LabReport : ClinicalDocumentKind.Other,
            VerificationState: DocumentVerificationState.Verified,
            LanguageTag: string.IsNullOrWhiteSpace(extracted.DetectedLanguageTag) ? "en-US" : extracted.DetectedLanguageTag,
            SourceFacilityName: extracted.SourceFacilityName,
            SpecimenOrExamAtUtc: extracted.SpecimenCollectedAtUtc ?? nowUtc,
            ReportedAtUtc: extracted.SpecimenCollectedAtUtc ?? nowUtc,
            ExtractionModelId: "DeterministicPdfExtractor/v2",
            ExtractionConfidence: observationCount > 0 ? 0.98m : 0.85m,
            IdentityMatchMode: matchMode,
            ExtractedHeaderName: extracted.ExtractedHeaderName,
            ExtractedHeaderDob: extracted.ExtractedHeaderDateOfBirth,
            IngestedAtUtc: nowUtc,
            ExtractedRedactedText: string.IsNullOrWhiteSpace(extracted.RedactedFullText) ? null : extracted.RedactedFullText);

    private Task<long> AppendDocumentVerifiedAuditAsync(
        Guid userId,
        long chatId,
        int threadId,
        Guid patientId,
        DocumentIdentityMatchMode matchMode,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        SecurityAuditEventType auditType = matchMode switch
        {
            DocumentIdentityMatchMode.ReroutedExactMatch => SecurityAuditEventType.PdfIdentityRerouted,
            DocumentIdentityMatchMode.UserConfirmedNameAlias => SecurityAuditEventType.PdfIdentityConfirmedAlias,
            _ => SecurityAuditEventType.PdfIdentityVerified,
        };

        return _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: auditType,
                Outcome: SecurityAuditOutcome.Allowed,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: userId,
                TelegramChatId: chatId,
                MessageThreadId: threadId,
                PatientId: patientId),
            ct);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal quarantine staging and resolution keyboard builder.")]
    private async Task QuarantineUploadAndPromptResolutionAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        IReadOnlyList<PatientProfile> householdPatients,
        EncryptedBlobDescriptor savedBlob,
        string mimeType,
        string originalFilename,
        ExtractedClinicalPdfDocument extracted,
        DocumentIdentityCheckResult identityCheck,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        Guid stagingId = UuidV7.NewUuidV7(nowUtc);
        DateTimeOffset expiresAtUtc = ComputeDefaultExpiry(nowUtc);
        await PersistQuarantinedStagingRowAsync(account.UserId, stagingId, activePatient.PatientId, savedBlob, originalFilename, extracted, identityCheck, nowUtc, expiresAtUtc, ct)
            .ConfigureAwait(false);

        _ = await _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.PdfIdentityQuarantined,
                Outcome: SecurityAuditOutcome.Quarantined,
                ActorKind: SecurityAuditActorKind.SystemGuard,
                UserId: account.UserId,
                TelegramUserId: senderUserId,
                TelegramChatId: update.ChatId,
                MessageThreadId: update.MessageThreadId,
                PatientId: activePatient.PatientId),
            ct).ConfigureAwait(false);

        QuarantinedUploadContext context = new(
            stagingId, account.UserId, activePatient.PatientId, update.ChatId, update.MessageThreadId, senderUserId,
            savedBlob.BlobId, savedBlob.PlaintextSha256Hex, savedBlob.PlaintextSizeBytes, originalFilename, mimeType,
            extracted, identityCheck, expiresAtUtc);

        string token8 = _stateStore.RegisterQuarantinedUpload(context);
        PatientProfile? matchedDependant = identityCheck.SuggestedHouseholdPatientId is Guid suggestedId
            ? householdPatients.FirstOrDefault(p => p.PatientId == suggestedId)
            : null;

        List<IReadOnlyList<BotInlineButton>> buttons = BuildQuarantineResolutionKeyboard(locale, token8, activePatient, matchedDependant, householdPatients, identityCheck);
        string promptText = BuildQuarantinePromptText(locale, activePatient, matchedDependant, extracted, identityCheck);

        _ = await _transport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, promptText, inlineKeyboard: buttons, protectContent: true, ct: ct)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Stages QuarantinedDocumentRecord in medical.db.")]
    private Task PersistQuarantinedStagingRowAsync(
        Guid userId,
        Guid stagingId,
        Guid activePatientId,
        EncryptedBlobDescriptor savedBlob,
        string originalFilename,
        ExtractedClinicalPdfDocument extracted,
        DocumentIdentityCheckResult identityCheck,
        DateTimeOffset nowUtc,
        DateTimeOffset expiresAtUtc,
        CancellationToken ct)
    {
        string stagedJson = JsonSerializer.Serialize(new { row_count = extracted.LabRows.Count, facility = extracted.SourceFacilityName });
        QuarantinedDocumentRecord staging = new(
            StagingId: stagingId,
            UploadedInPatientId: activePatientId,
            SuggestedPatientId: identityCheck.SuggestedHouseholdPatientId,
            BlobId: savedBlob.BlobId,
            BlobRelativePath: savedBlob.BlobRelativePath,
            BlobSha256Hex: savedBlob.PlaintextSha256Hex,
            BlobSizeBytes: savedBlob.PlaintextSizeBytes,
            OriginalFilename: originalFilename,
            DetectedLanguageTag: string.IsNullOrWhiteSpace(extracted.DetectedLanguageTag) ? "en-US" : extracted.DetectedLanguageTag,
            ExtractedHeaderName: extracted.ExtractedHeaderName,
            ExtractedHeaderDob: extracted.ExtractedHeaderDateOfBirth,
            MismatchReasonCode: MapBranchToMismatchReasonCode(identityCheck.Branch),
            StagedExtractionJson: stagedJson,
            ResolutionState: "awaiting_user",
            CreatedAtUtc: nowUtc,
            ExpiresAtUtc: expiresAtUtc,
            ResolvedAtUtc: null);

        return _medicalVault.StageQuarantinedDocumentAsync(userId, staging, ct);
    }

    private static string BuildQuarantinePromptText(
        string locale,
        PatientProfile activePatient,
        PatientProfile? matchedDependant,
        ExtractedClinicalPdfDocument extracted,
        DocumentIdentityCheckResult identityCheck)
    {
        bool isHardDobBlock = identityCheck.HasHardDobConflict
            || identityCheck.Branch is DocumentIdentityBranch.HouseholdMemberMismatch or DocumentIdentityBranch.UnknownPersonDobMismatch;

        return isHardDobBlock
            ? BotLocalizedTextCatalog.HardDobMismatchMessage(locale, activePatient, extracted.ExtractedHeaderDateOfBirth, extracted.ExtractedHeaderName, matchedDependant)
            : BotLocalizedTextCatalog.SoftQuarantineIdentityMessage(locale, activePatient, identityCheck.Branch, extracted.ExtractedHeaderName);
    }

    private static List<IReadOnlyList<BotInlineButton>> BuildQuarantineResolutionKeyboard(
        string locale,
        string token8,
        PatientProfile activePatient,
        PatientProfile? matchedDependant,
        IReadOnlyList<PatientProfile> householdPatients,
        DocumentIdentityCheckResult identityCheck)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        List<IReadOnlyList<BotInlineButton>> rows = [];
        bool hardDobConflict = identityCheck.HasHardDobConflict
            || identityCheck.Branch is DocumentIdentityBranch.HouseholdMemberMismatch or DocumentIdentityBranch.UnknownPersonDobMismatch;

        foreach (DocumentResolutionAction action in identityCheck.AllowedActions)
        {
            BotInlineButton? button = CreateQuarantineResolutionButton(
                action,
                normalized,
                token8,
                activePatient,
                matchedDependant,
                householdPatients,
                identityCheck,
                hardDobConflict);
            if (button is not null)
            {
                rows.Add([button]);
            }
        }

        return rows;
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal inline button factory mapping quarantine resolution actions.")]
    private static BotInlineButton? CreateQuarantineResolutionButton(
        DocumentResolutionAction action,
        string normalized,
        string token8,
        PatientProfile activePatient,
        PatientProfile? matchedDependant,
        IReadOnlyList<PatientProfile> householdPatients,
        DocumentIdentityCheckResult identityCheck,
        bool hardDobConflict)
    {
        switch (action)
        {
            case DocumentResolutionAction.RouteToMatchingDependantTopic:
                PatientProfile? routeTarget = ResolveQuarantineKeyboardRouteTarget(activePatient, matchedDependant, householdPatients, identityCheck);
                if (routeTarget is null)
                {
                    return null;
                }

                string routeLabel = normalized switch
                {
                    LanguageMirroringService.RussianLocale => $"Направить в профиль {routeTarget.DisplayName}",
                    LanguageMirroringService.CzechLocale => $"Přesměrovat na {routeTarget.DisplayName}",
                    _ => $"Route to {routeTarget.DisplayName}",
                };
                return new BotInlineButton(routeLabel, $"qdoc:{token8}:route");

            case DocumentResolutionAction.CreateNewDependantProfile:
                string createLabel = normalized switch
                {
                    LanguageMirroringService.RussianLocale => "Добавить члена семьи",
                    LanguageMirroringService.CzechLocale => "Přidat člena rodiny",
                    _ => "Add Family Member",
                };
                return new BotInlineButton(createLabel, $"qdoc:{token8}:newdep");

            case DocumentResolutionAction.ConfirmAliasForActivePatient when !hardDobConflict:
                return new BotInlineButton(FormatConfirmPatientButtonLabel(normalized, activePatient.DisplayName), $"qdoc:{token8}:alias");

            case DocumentResolutionAction.ConfirmMissingHeaderForActivePatient when !hardDobConflict:
                return new BotInlineButton(FormatConfirmPatientButtonLabel(normalized, activePatient.DisplayName), $"qdoc:{token8}:nohdr");

            case DocumentResolutionAction.DiscardUpload:
                string discardLabel = normalized switch
                {
                    LanguageMirroringService.RussianLocale => "Отклонить загрузку",
                    LanguageMirroringService.CzechLocale => "Zahodit nahrání",
                    _ => "Discard Upload",
                };
                return new BotInlineButton(discardLabel, $"qdoc:{token8}:discard");

            default:
                return null;
        }
    }

    private static string FormatConfirmPatientButtonLabel(string normalized, string displayName) =>
        normalized switch
        {
            LanguageMirroringService.RussianLocale => $"Подтвердить ({displayName})",
            LanguageMirroringService.CzechLocale => $"Potvrdit ({displayName})",
            _ => $"Confirm ({displayName})",
        };

    private static PatientProfile? ResolveQuarantineKeyboardRouteTarget(
        PatientProfile activePatient,
        PatientProfile? matchedDependant,
        IReadOnlyList<PatientProfile> householdPatients,
        DocumentIdentityCheckResult identityCheck)
    {
        if (matchedDependant is not null)
        {
            return matchedDependant;
        }

        return identityCheck.ExtractedHeaderDateOfBirth is null
            ? householdPatients.FirstOrDefault(p => p.PatientId != activePatient.PatientId)
            : null;
    }

    private async Task HandleQuarantinedDocumentCallbackAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        string locale,
        string data,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        string[] parts = data.Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return;
        }

        string token8 = parts[1];
        string action = parts[2];
        QuarantinedUploadContext? quarantined = _stateStore.TryGetQuarantinedUpload(token8, nowUtc);
        if (quarantined is null
            || quarantined.UserId != account.UserId
            || quarantined.ChatId != update.ChatId
            || quarantined.ExpectedSenderUserId != senderUserId)
        {
            return;
        }

        await ExecuteQuarantinedCallbackActionAsync(update, senderUserId, account, quarantined, token8, action, locale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal quarantine callback action router forwarding verified context and clock.")]
    private async Task ExecuteQuarantinedCallbackActionAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        QuarantinedUploadContext quarantined,
        string token8,
        string action,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        switch (action)
        {
            case "discard":
                await DiscardQuarantinedUploadAsync(update, senderUserId, account, quarantined, token8, locale, nowUtc, ct).ConfigureAwait(false);
                break;

            case "route" when quarantined.IdentityCheck.AllowedActions.Contains(DocumentResolutionAction.RouteToMatchingDependantTopic):
                await ResolveQuarantineRouteToHouseholdAsync(update, account, quarantined, token8, locale, nowUtc, ct).ConfigureAwait(false);
                break;

            case "newdep" when quarantined.IdentityCheck.AllowedActions.Contains(DocumentResolutionAction.CreateNewDependantProfile):
                DependantWizardState depWizard = _stateStore.StartDependantWizard(
                    update.ChatId,
                    update.MessageThreadId,
                    prefilledName: quarantined.ExtractedDocument.ExtractedHeaderName,
                    prefilledDob: quarantined.ExtractedDocument.ExtractedHeaderDateOfBirth,
                    pendingQuarantineToken: token8);
                _ = await PromptNextDependantWizardStepAsync(update.ChatId, update.MessageThreadId, depWizard, locale, ct).ConfigureAwait(false);
                break;

            case "alias" when IsActivePatientConfirmationPermitted(quarantined, DocumentResolutionAction.ConfirmAliasForActivePatient):
                await ConfirmSoftQuarantineForActivePatientAsync(update, account, quarantined, token8, saveAlias: true, locale, nowUtc, ct)
                    .ConfigureAwait(false);
                break;

            case "nohdr" when IsActivePatientConfirmationPermitted(quarantined, DocumentResolutionAction.ConfirmMissingHeaderForActivePatient):
                await ConfirmSoftQuarantineForActivePatientAsync(update, account, quarantined, token8, saveAlias: false, locale, nowUtc, ct)
                    .ConfigureAwait(false);
                break;
        }
    }

    private static bool IsActivePatientConfirmationPermitted(
        QuarantinedUploadContext quarantined,
        DocumentResolutionAction requiredAction) =>
        !quarantined.IdentityCheck.HasHardDobConflict
        && quarantined.IdentityCheck.AllowsActivePatientConfirmation
        && quarantined.IdentityCheck.AllowedActions.Contains(requiredAction);

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal discard handler cleaning staging row, encrypted blob, and audit log.")]
    private async Task DiscardQuarantinedUploadAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        QuarantinedUploadContext quarantined,
        string token8,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        _ = _stateStore.RemoveQuarantinedUpload(token8);
        _ = await _blobStore.DeleteBlobAsync(account.UserId, quarantined.BlobId, ct).ConfigureAwait(false);
        await UpdateStagingResolutionStateAsync(account.UserId, quarantined.StagingId, "discarded", nowUtc, ct).ConfigureAwait(false);
        _ = await _controlPlane.AppendSecurityAuditEventAsync(
            new NewSecurityAuditEvent(
                OccurredAtUtc: nowUtc,
                EventType: SecurityAuditEventType.PdfIdentityDiscarded,
                Outcome: SecurityAuditOutcome.Allowed,
                ActorKind: SecurityAuditActorKind.TelegramUser,
                UserId: account.UserId,
                TelegramUserId: senderUserId,
                TelegramChatId: update.ChatId,
                MessageThreadId: update.MessageThreadId,
                PatientId: quarantined.ActivePatientId),
            ct).ConfigureAwait(false);

        string discardedMsg = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Карантинная загрузка отклонена, зашифрованный файл удалён.",
            LanguageMirroringService.CzechLocale => "Karanténní nahrávka byla zahozena a šifrovaný soubor smazán.",
            _ => "Quarantined upload discarded and encrypted blob deleted.",
        };
        await EditOrSendCallbackOutcomeAsync(update, discardedMsg, ct).ConfigureAwait(false);
    }

    private async Task ResolveQuarantineRouteToHouseholdAsync(
        BotInboundUpdate update,
        AccountRecord account,
        QuarantinedUploadContext quarantined,
        string token8,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (quarantined.UserId != account.UserId
            || !quarantined.IdentityCheck.AllowedActions.Contains(DocumentResolutionAction.RouteToMatchingDependantTopic))
        {
            return;
        }

        IReadOnlyList<PatientProfile> household = await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false);

        PatientProfile? targetPatient = await ResolveVerifiedHouseholdRouteTargetAsync(account.UserId, quarantined, household, ct)
            .ConfigureAwait(false);
        if (targetPatient is null)
        {
            return;
        }

        _ = _stateStore.RemoveQuarantinedUpload(token8);

        int targetThreadId = await EnsureClinicalThreadForPatientAsync(account.UserId, update.ChatId, targetPatient, nowUtc, ct)
            .ConfigureAwait(false);

        await RerouteAndCommitQuarantinedDocumentAsync(account, quarantined, targetPatient, targetThreadId, locale, nowUtc, ct)
            .ConfigureAwait(false);

        string routedNotice = $"Routed document to {targetPatient.DisplayName} (thread #{targetThreadId.ToString(CultureInfo.InvariantCulture)}).";
        await EditOrSendCallbackOutcomeAsync(update, routedNotice, ct).ConfigureAwait(false);
    }

    private async Task<PatientProfile?> ResolveVerifiedHouseholdRouteTargetAsync(
        Guid userId,
        QuarantinedUploadContext quarantined,
        IReadOnlyList<PatientProfile> household,
        CancellationToken ct)
    {
        PatientProfile? candidateTarget = SelectQuarantineRouteCandidate(quarantined, household);
        if (candidateTarget is null)
        {
            return null;
        }

        PatientProfile? targetPatient = await _medicalVault
            .GetPatientByIdAsync(userId, candidateTarget.PatientId, ct)
            .ConfigureAwait(false);
        if (targetPatient is null || targetPatient.IsArchived || targetPatient.PatientId == quarantined.ActivePatientId)
        {
            return null;
        }

        return IsQuarantinedDocumentCompatibleWithTargetPatient(quarantined, targetPatient, household)
            ? targetPatient
            : null;
    }

    private static PatientProfile? SelectQuarantineRouteCandidate(
        QuarantinedUploadContext quarantined,
        IReadOnlyList<PatientProfile> household)
    {
        if (quarantined.IdentityCheck.SuggestedHouseholdPatientId is Guid suggestedId)
        {
            return household.FirstOrDefault(p => p.PatientId == suggestedId && p.PatientId != quarantined.ActivePatientId);
        }

        return quarantined.ExtractedDocument.ExtractedHeaderDateOfBirth is null
            ? household.FirstOrDefault(p => p.PatientId != quarantined.ActivePatientId)
            : null;
    }

    private async Task<int> EnsureClinicalThreadForPatientAsync(
        Guid userId,
        long chatId,
        PatientProfile targetPatient,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        TopicPatientRouteRecord? targetRoute = await _controlPlane
            .GetTopicRouteByPatientAndPurposeAsync(userId, targetPatient.PatientId, TopicPurpose.Clinical, ct)
            .ConfigureAwait(false);

        if (targetRoute is { RouteStatus: TopicRouteStatus.Active })
        {
            return targetRoute.MessageThreadId;
        }

        ExactClinicalAge targetAge = targetPatient.GetCurrentAge(_timeProvider);
        string title = targetPatient.Relationship == PatientRelationship.Self
            ? SpecialistPersonaRegistry.FormatSelfTopicTitle(TopicPurpose.Clinical, targetPatient)
            : BotLocalizedTextCatalog.FormatDependantTopicTitle(targetPatient.DisplayName, targetAge.IsPediatric);
        int createdThreadId = await _transport.CreateForumTopicAsync(chatId, title, ct).ConfigureAwait(false);
        _ = await _controlPlane.UpsertTopicRouteAsync(
            new UpsertTopicRouteRequest(
                RouteId: UuidV7.NewUuidV7(nowUtc),
                UserId: userId,
                TelegramChatId: chatId,
                MessageThreadId: createdThreadId,
                PatientId: targetPatient.PatientId,
                Relationship: targetPatient.Relationship,
                TopicPurpose: TopicPurpose.Clinical,
                TimestampUtc: nowUtc),
            ct).ConfigureAwait(false);
        return createdThreadId;
    }

    private async Task RerouteAndCommitQuarantinedDocumentAsync(
        AccountRecord account,
        QuarantinedUploadContext quarantined,
        PatientProfile targetPatient,
        int targetThreadId,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        EncryptedBlobDescriptor resealed = await ResealBlobForPatientAsync(
            account.UserId,
            quarantined.ActivePatientId,
            targetPatient.PatientId,
            quarantined.BlobId,
            quarantined.BlobSha256Hex,
            nowUtc,
            ct).ConfigureAwait(false);

        await UpdateStagingResolutionStateAsync(account.UserId, quarantined.StagingId, "rerouted", nowUtc, ct).ConfigureAwait(false);

        await CommitVerifiedUploadAndNotifyAsync(
            account,
            targetPatient,
            quarantined.ChatId,
            targetThreadId,
            resealed,
            quarantined.MimeType,
            quarantined.OriginalFilename,
            quarantined.ExtractedDocument,
            DocumentIdentityMatchMode.ReroutedExactMatch,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);

        if (resealed.BlobId != quarantined.BlobId)
        {
            _ = await _blobStore.DeleteBlobAsync(account.UserId, quarantined.BlobId, ct).ConfigureAwait(false);
        }
    }

    private static bool IsQuarantinedDocumentCompatibleWithTargetPatient(
        QuarantinedUploadContext quarantined,
        PatientProfile targetPatient,
        IReadOnlyList<PatientProfile> household)
    {
        DateOnly? extractedDob = quarantined.ExtractedDocument.ExtractedHeaderDateOfBirth
            ?? quarantined.IdentityCheck.ExtractedHeaderDateOfBirth;
        if (extractedDob is DateOnly docDob && targetPatient.DateOfBirth != docDob)
        {
            return false;
        }

        DocumentIdentityCheckResult targetEvaluation = PdfPatientIdentityEvaluator.Evaluate(
            targetPatient,
            household,
            quarantined.ExtractedDocument.ExtractedHeaderName,
            extractedDob);

        return !targetEvaluation.HasHardDobConflict
            && targetEvaluation.Branch is not (DocumentIdentityBranch.HouseholdMemberMismatch or DocumentIdentityBranch.UnknownPersonDobMismatch);
    }

    private async Task ConfirmSoftQuarantineForActivePatientAsync(
        BotInboundUpdate update,
        AccountRecord account,
        QuarantinedUploadContext quarantined,
        string token8,
        bool saveAlias,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        PatientProfile? activePatient = await _medicalVault
            .GetPatientByIdAsync(account.UserId, quarantined.ActivePatientId, ct)
            .ConfigureAwait(false);
        if (activePatient is null)
        {
            return;
        }

        DateOnly? extractedDob = quarantined.ExtractedDocument.ExtractedHeaderDateOfBirth
            ?? quarantined.IdentityCheck.ExtractedHeaderDateOfBirth;
        if (extractedDob is DateOnly docDob && activePatient.IsDemographicsConfirmed && docDob != activePatient.DateOfBirth)
        {
            return;
        }

        _ = _stateStore.RemoveQuarantinedUpload(token8);
        if (saveAlias)
        {
            activePatient = await AppendVerifiedPatientAliasIfNewAsync(
                account.UserId,
                activePatient,
                quarantined.ExtractedDocument.ExtractedHeaderName,
                nowUtc,
                ct).ConfigureAwait(false);
        }

        await UpdateStagingResolutionStateAsync(account.UserId, quarantined.StagingId, "committed", nowUtc, ct).ConfigureAwait(false);

        EncryptedBlobDescriptor existingDescriptor = new(
            BlobId: quarantined.BlobId,
            BlobRelativePath: $"blobs/{UuidV7.FormatCanonical(quarantined.BlobId)}.enc",
            PlaintextSha256Hex: quarantined.BlobSha256Hex,
            PlaintextSizeBytes: quarantined.BlobSizeBytes,
            CiphertextEnvelopeSizeBytes: quarantined.BlobSizeBytes,
            EncryptedAtUtc: nowUtc);

        DocumentIdentityMatchMode mode = saveAlias
            ? DocumentIdentityMatchMode.UserConfirmedNameAlias
            : DocumentIdentityMatchMode.UserConfirmedMissingHeader;

        activePatient = await CommitVerifiedUploadAndNotifyAsync(
            account,
            activePatient,
            quarantined.ChatId,
            quarantined.MessageThreadId,
            existingDescriptor,
            quarantined.MimeType,
            quarantined.OriginalFilename,
            quarantined.ExtractedDocument,
            mode,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);

        await EditOrSendCallbackOutcomeAsync(update, $"Confirmed for {activePatient.DisplayName}.", ct).ConfigureAwait(false);
    }

    private async Task<PatientProfile> AppendVerifiedPatientAliasIfNewAsync(
        Guid userId,
        PatientProfile activePatient,
        string? rawAlias,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawAlias))
        {
            return activePatient;
        }

        string candidateAlias = rawAlias.Trim();
        if (candidateAlias.Length > 200
            || string.Equals(candidateAlias, activePatient.DisplayName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidateAlias, activePatient.LegalFullName, StringComparison.OrdinalIgnoreCase)
            || activePatient.VerifiedNameAliases.Contains(candidateAlias, StringComparer.OrdinalIgnoreCase))
        {
            return activePatient;
        }

        List<string> updatedAliases = [.. activePatient.VerifiedNameAliases, candidateAlias];
        return await _medicalVault.UpsertPatientProfileAsync(
            userId,
            activePatient with
            {
                VerifiedNameAliases = updatedAliases,
                UpdatedAtUtc = nowUtc,
            },
            ct).ConfigureAwait(false);
    }

    private async Task<EncryptedBlobDescriptor> ResealBlobForPatientAsync(
        Guid userId,
        Guid sourcePatientId,
        Guid targetPatientId,
        Guid blobId,
        string sha256Hex,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        Guid immutableVersionBlobId = UuidV7.NewUuidV7(nowUtc);
        Stream plaintextStream = await _blobStore
            .OpenDecryptedReadAsync(userId, sourcePatientId, blobId, sha256Hex, ct)
            .ConfigureAwait(false);
        await using (plaintextStream.ConfigureAwait(false))
        {
            return await _blobStore.SaveEncryptedAsync(
                new SaveEncryptedBlobRequest(
                    UserId: userId,
                    PatientId: targetPatientId,
                    BlobId: immutableVersionBlobId,
                    ExpectedPlaintextSha256Hex: sha256Hex,
                    EncryptedAtUtc: nowUtc),
                plaintextStream,
                ct).ConfigureAwait(false);
        }
    }

    private async Task UpdateStagingResolutionStateAsync(
        Guid userId,
        Guid stagingId,
        string resolutionState,
        DateTimeOffset resolvedAtUtc,
        CancellationToken ct)
    {
        SqliteConnection connection = await _connectionFactory.OpenMedicalVaultConnectionAsync(userId, ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE document_intake_staging
                SET resolution_state = $state,
                    resolved_at_utc = $resolved_at
                WHERE staging_id = $staging_id;
                """;
            cmd.Parameters.AddWithValue("$state", resolutionState);
            cmd.Parameters.AddWithValue("$resolved_at", resolvedAtUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$staging_id", UuidV7.FormatCanonical(stagingId));
            _ = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<LabObservationRecord>> NormalizeExtractedLabObservationsAsync(
        ExtractedClinicalPdfDocument extracted,
        PatientProfile patient,
        Guid documentId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        IReadOnlyList<LabObservationRecord> rawRecords = extracted.ToLabObservationRecords(
            patient.PatientId,
            documentId,
            patient.DateOfBirth,
            nowUtc);

        List<LabObservationRecord> enriched = new(rawRecords.Count);
        foreach (LabObservationRecord obs in rawRecords)
        {
            enriched.Add(await EnrichSingleLabObservationAsync(obs, patient, extracted.DetectedLanguageTag, ct).ConfigureAwait(false));
        }

        return enriched;
    }

    private async Task<LabObservationRecord> EnrichSingleLabObservationAsync(
        LabObservationRecord obs,
        PatientProfile patient,
        string? detectedLanguageTag,
        CancellationToken ct)
    {
        LabObservationRecord current = obs;
        if (current.LoincCode is null)
        {
            AnalyteCatalogMatch? match = await _catalog
                .LookupAnalyteAsync(current.RawAnalyteName, current.SpecimenMatrix, detectedLanguageTag, ct)
                .ConfigureAwait(false);
            if (match is not null)
            {
                current = current with
                {
                    LoincCode = match.LoincCode,
                    LoincMappingStatus = match.MappingStatus,
                    CanonicalAnalyteNameEn = match.CanonicalNameEn,
                    CanonicalUcumUnit = current.CanonicalUcumUnit ?? match.CanonicalUcumUnit,
                };
            }
        }

        if (current.LoincCode is LoincCode loinc
            && current.NumericValueCanonical is decimal numericVal
            && current.CanonicalUcumUnit is UcumUnit ucum)
        {
            DateOnly obsDate = DateOnly.FromDateTime(current.SpecimenCollectedAtUtc.UtcDateTime);
            ExactClinicalAge obsAge = patient.GetAgeAt(obsDate);

            CalculationOutcome<ReferenceIntervalEvaluationResult> eval = ReferenceIntervalEvaluator.Evaluate(
                loinc, numericVal, ucum.Value, obsAge, patient.SexAtBirth, current.LabReferenceRangeLow, current.LabReferenceRangeHigh);

            if (eval.IsSuccess && eval.Value is ReferenceIntervalEvaluationResult evaluated)
            {
                current = current with
                {
                    EvaluatedAbnormalFlag = evaluated.Classification,
                    EffectiveReferenceRangeLow = evaluated.EffectiveReferenceLow,
                    EffectiveReferenceRangeHigh = evaluated.EffectiveReferenceHigh,
                    ReferenceRangeSource = evaluated.RangeSource,
                };
            }
        }

        return current;
    }

    private async Task HandleClinicalChartCallbackAsync(
        BotInboundUpdate update,
        AccountRecord account,
        string locale,
        string data,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(update.CallbackQueryId))
        {
            await _transport.AnswerCallbackQueryAsync(update.CallbackQueryId, ct: ct).ConfigureAwait(false);
        }

        TopicPatientRouteRecord? route = await _controlPlane
            .ResolveActiveTopicRouteAsync(update.ChatId, update.MessageThreadId, ct)
            .ConfigureAwait(false);

        PatientProfile? patient;
        int effectiveThreadId;
        if (route is not null)
        {
            if (route.UserId != account.UserId || route.TopicPurpose != TopicPurpose.Clinical)
            {
                return;
            }

            patient = await _medicalVault.GetPatientByIdAsync(account.UserId, route.PatientId, ct).ConfigureAwait(false);
            effectiveThreadId = route.MessageThreadId;
        }
        else if (update.MessageThreadId == 0)
        {
            IReadOnlyList<PatientProfile> household = await _medicalVault
                .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
                .ConfigureAwait(false);
            patient = household.FirstOrDefault(static p => p.Relationship == PatientRelationship.Self);
            effectiveThreadId = 0;
        }
        else
        {
            return;
        }

        if (patient is null)
        {
            return;
        }

        SqlitePatientClinicalScope clinicalScope = CreateClinicalScope(
            account.UserId,
            patient,
            update.ChatId,
            effectiveThreadId,
            locale);

        string analyteArg = data["chart:".Length..];
        await RenderAndSendClinicalBiomarkerChartAsync(
            update.ChatId,
            effectiveThreadId,
            patient,
            clinicalScope,
            analyteArg,
            locale,
            nowUtc,
            ct).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal biomarker chart renderer & sender.")]
    private async Task RenderAndSendClinicalBiomarkerChartAsync(
        long chatId,
        int messageThreadId,
        PatientProfile patient,
        SqlitePatientClinicalScope clinicalScope,
        string analyteQuery,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        IReadOnlyList<ActiveSeriesObservationRecord> activeRows = await clinicalScope
            .QueryActiveSeriesObservationsAsync(null, null, null, int.MaxValue, ct)
            .ConfigureAwait(false);

        List<BiomarkerChartObservation> allRows = activeRows.Select(ToChartObservation).ToList();
        (LoincCode? targetLoinc, List<BiomarkerChartObservation> series) = await ResolveChartSeriesAsync(allRows, analyteQuery, locale, ct)
            .ConfigureAwait(false);

        if (targetLoinc is null || series.Count == 0)
        {
            IReadOnlyList<LabObservationRecord> legacyRows = await clinicalScope
                .GetLabObservationsAsync(null, null, null, int.MaxValue, ct)
                .ConfigureAwait(false);
            allRows = legacyRows.Select(ToChartObservation).ToList();
            (targetLoinc, series) = await ResolveChartSeriesAsync(allRows, analyteQuery, locale, ct).ConfigureAwait(false);
            if (targetLoinc is null || series.Count == 0)
            {
                await SendEmptyBiomarkerChartNoticeAsync(chatId, messageThreadId, locale, ct).ConfigureAwait(false);
                return;
            }
        }

        ExactClinicalAge age = patient.GetAgeAt(DateOnly.FromDateTime(nowUtc.UtcDateTime));
        bool confirmedPediatric = patient.IsDemographicsConfirmed && age.IsPediatric;
        string normalizedLocale = LanguageMirroringService.NormalizeLocale(locale);
        ClinicalBiomarkerChartSpecDto spec = BuildBiomarkerChartSpec(patient, age, targetLoinc, series, normalizedLocale);

        ReadOnlyMemory<byte> pngBytes = await _clinicalChartRenderer
            .RenderBiomarkerChartPngAsync(spec, ct)
            .ConfigureAwait(false);

        string analyteTitle = series[0].DisplayNameEn;
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(normalizedLocale, confirmedPediatric);
        string caption = $"{patient.DisplayName} — {analyteTitle} ({spec.CanonicalUnit.Value}, LOINC {targetLoinc.Value})\n{disclaimer}";
        if (caption.Length > 1000)
        {
            caption = caption[..1000];
        }

        _ = await _transport.SendPhotoPngAsync(
            pngBytes,
            chatId: chatId,
            messageThreadId: messageThreadId,
            fileName: $"biomarker-{targetLoinc.Value}.png",
            caption: caption,
            protectContent: true,
            ct: ct).ConfigureAwait(false);
    }

    private Task<int> SendEmptyBiomarkerChartNoticeAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string emptyMsg = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "Числовые лабораторные наблюдения для построения графика по выбранному показателю пока не найдены.",
            LanguageMirroringService.CzechLocale => "Pro zadaný analyt zatím nejsou v dokumentaci uloženy žádné číselné laboratorní hodnoty.",
            _ => "No quantitative laboratory observations were found for the requested analyte to render a trend chart.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, emptyMsg, ct: ct);
    }

    private static ClinicalBiomarkerChartSpecDto BuildBiomarkerChartSpec(
        PatientProfile patient,
        ExactClinicalAge age,
        LoincCode targetLoinc,
        List<BiomarkerChartObservation> series,
        string normalizedLocale)
    {
        UcumUnit canonicalUnit = new(string.IsNullOrWhiteSpace(series[0].CanonicalUnitUcum) ? "1" : series[0].CanonicalUnitUcum);
        string analyteTitle = series[0].DisplayNameEn;
        List<ClinicalBiomarkerChartPointDto> points = [];
        int segmentIdx = 0;
        string previousMethod = series[0].MethodEquivalenceKey;

        for (int i = 0; i < series.Count; i++)
        {
            BiomarkerChartObservation obs = series[i];
            if (obs.CanonicalValue is not decimal value)
            {
                continue;
            }

            if (i > 0 && !string.Equals(obs.MethodEquivalenceKey, previousMethod, StringComparison.Ordinal))
            {
                segmentIdx++;
                previousMethod = obs.MethodEquivalenceKey;
            }

            points.Add(new ClinicalBiomarkerChartPointDto(
                obs.ObservedAtUtc,
                value,
                obs.Abnormality,
                segmentIdx));
        }

        List<ClinicalReferenceBandSegmentDto> bands = [];
        DateTimeOffset minTime = points[0].ObservedAtUtc;
        DateTimeOffset maxTime = points[^1].ObservedAtUtc == minTime ? minTime.AddDays(1) : points[^1].ObservedAtUtc;
        BiomarkerChartObservation latestObs = series[^1];
        if (latestObs.CanonicalRefLow.HasValue || latestObs.CanonicalRefHigh.HasValue)
        {
            bands.Add(new ClinicalReferenceBandSegmentDto(minTime.AddDays(-1), maxTime.AddDays(1), latestObs.CanonicalRefLow, latestObs.CanonicalRefHigh, "Ref"));
        }

        string subtitle = patient.IsDemographicsConfirmed
            ? $"{patient.DisplayName} ({age.Years.ToString(CultureInfo.InvariantCulture)}y, {age.Mode})"
            : patient.DisplayName;
        string xAxis = string.Equals(normalizedLocale, LanguageMirroringService.RussianLocale, StringComparison.Ordinal) ? "Дата" : "Date";
        return new ClinicalBiomarkerChartSpecDto(
            LoincCode: targetLoinc,
            CanonicalUnit: canonicalUnit,
            TitleLocalized: $"{analyteTitle} — Longitudinal Trend",
            SubtitleLocalized: subtitle,
            XAxisLabelLocalized: xAxis,
            YAxisLabelLocalized: $"{analyteTitle} ({canonicalUnit.Value})",
            LocaleTag: normalizedLocale,
            Points: points,
            ReferenceBands: bands);
    }

    private async Task<(LoincCode? Loinc, List<BiomarkerChartObservation> Series)> ResolveChartSeriesAsync(
        IReadOnlyList<BiomarkerChartObservation> allRows,
        string analyteQuery,
        string locale,
        CancellationToken ct)
    {
        List<BiomarkerChartObservation> quantitative = allRows
            .Where(static row => row.CanonicalValue.HasValue
                && string.Equals(row.CodeSystem, "loinc", StringComparison.Ordinal)
                && LoincCode.TryParse(row.CodeValue, out _))
            .ToList();
        if (quantitative.Count == 0)
        {
            return (null, []);
        }

        string? resolvedCode = null;
        if (!string.IsNullOrWhiteSpace(analyteQuery))
        {
            if (LoincCode.TryParse(analyteQuery.Trim(), out LoincCode? directLoinc))
            {
                resolvedCode = directLoinc.Value;
            }
            else
            {
                AnalyteCatalogMatch? match = await _catalog
                    .LookupAnalyteAsync(analyteQuery.Trim(), specimenMatrixHint: null, languageTagHint: locale, ct)
                    .ConfigureAwait(false);
                resolvedCode = match?.LoincCode?.Value;
            }

            if (resolvedCode is null)
            {
                BiomarkerChartObservation? fuzzy = quantitative.LastOrDefault(row =>
                    row.DisplayNameEn.Contains(analyteQuery, StringComparison.OrdinalIgnoreCase)
                    || row.NameText.Contains(analyteQuery, StringComparison.OrdinalIgnoreCase));
                resolvedCode = fuzzy?.CodeValue;
            }
        }
        else
        {
            resolvedCode = quantitative[^1].CodeValue;
        }

        if (!LoincCode.TryParse(resolvedCode, out LoincCode? resolvedLoinc))
        {
            return (null, []);
        }

        List<BiomarkerChartObservation> filtered = quantitative
            .Where(row => string.Equals(row.CodeValue, resolvedLoinc.Value, StringComparison.Ordinal))
            .OrderBy(static row => row.ObservedAtUtc)
            .ToList();

        return filtered.Count > 0 ? (resolvedLoinc, filtered) : (null, []);
    }

    private static BiomarkerChartObservation ToChartObservation(ActiveSeriesObservationRecord row) =>
        new(
            row.CodeSystem,
            row.CodeValue,
            string.IsNullOrWhiteSpace(row.DisplayNameEn) ? row.NameText : row.DisplayNameEn,
            row.NameText,
            row.CanonicalValue,
            row.CanonicalUnitUcum,
            row.ObservedAtUtc,
            row.MethodEquivalenceKey,
            ParseComputedFlag(row.ComputedFlag) ?? LabAbnormalityClassification.Indeterminate,
            row.CanonicalRefLow,
            row.CanonicalRefHigh);

    private static BiomarkerChartObservation ToChartObservation(LabObservationRecord row) =>
        new(
            row.LoincCode is null ? "local" : "loinc",
            row.LoincCode?.Value ?? string.Empty,
            row.CanonicalAnalyteNameEn ?? row.RawAnalyteName,
            row.RawAnalyteName,
            row.NumericValueCanonical,
            row.CanonicalUcumUnit?.Value ?? "1",
            row.SpecimenCollectedAtUtc,
            row.AssayMethodology?.ToString() ?? string.Empty,
            row.EvaluatedAbnormalFlag,
            row.EffectiveReferenceRangeLow ?? row.LabReferenceRangeLow,
            row.EffectiveReferenceRangeHigh ?? row.LabReferenceRangeHigh);

    private sealed record BiomarkerChartObservation(
        string CodeSystem,
        string CodeValue,
        string DisplayNameEn,
        string NameText,
        decimal? CanonicalValue,
        string CanonicalUnitUcum,
        DateTimeOffset ObservedAtUtc,
        string MethodEquivalenceKey,
        LabAbnormalityClassification Abnormality,
        decimal? CanonicalRefLow,
        decimal? CanonicalRefHigh);

    private static LabAbnormalityClassification? ParseComputedFlag(string flag) =>
        flag switch
        {
            "N" => LabAbnormalityClassification.Normal,
            "L" => LabAbnormalityClassification.Low,
            "LL" => LabAbnormalityClassification.CriticalPanicLow,
            "H" => LabAbnormalityClassification.High,
            "HH" => LabAbnormalityClassification.CriticalPanicHigh,
            _ => null,
        };

    private static string TrendChartButtonLabel(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "График динамики",
            LanguageMirroringService.CzechLocale => "Graf vývoje",
            LanguageMirroringService.UkrainianLocale => "Графік динаміки",
            LanguageMirroringService.GermanLocale => "Verlaufsdiagramm",
            LanguageMirroringService.SpanishLocale => "Gráfico de evolución",
            LanguageMirroringService.FrenchLocale => "Graphique d'évolution",
            LanguageMirroringService.PolishLocale => "Wykres trendu",
            LanguageMirroringService.ItalianLocale => "Grafico dell'andamento",
            LanguageMirroringService.PortugueseLocale => "Gráfico de evolução",
            _ => "View Trend Chart",
        };

    private async Task EditOrSendCallbackOutcomeAsync(BotInboundUpdate update, string text, CancellationToken ct)
    {
        if (update.MessageId is int messageId)
        {
            await _transport.EditMessageTextAsync(update.ChatId, messageId, text, inlineKeyboard: null, ct: ct).ConfigureAwait(false);
            return;
        }

        _ = await _transport.SendTextMessageAsync(update.ChatId, update.MessageThreadId, text, ct: ct).ConfigureAwait(false);
    }

    private static string MapBranchToMismatchReasonCode(DocumentIdentityBranch branch) =>
        branch switch
        {
            DocumentIdentityBranch.HouseholdMemberMismatch => "sibling_or_self_match",
            DocumentIdentityBranch.UnknownPersonDobMismatch => "dob_mismatch_unknown_person",
            DocumentIdentityBranch.SameDobUnrecognizedNameVariant => "name_variant_same_dob",
            _ => "missing_header_identity",
        };

    private static bool TryDetectSupportedMimeType(ReadOnlySpan<byte> bytes, out string mimeType, out bool isPdf)
    {
        mimeType = string.Empty;
        isPdf = false;
        if (bytes.Length < 8)
        {
            return false;
        }

        if (bytes[..5].SequenceEqual(PdfMagic))
        {
            mimeType = "application/pdf";
            isPdf = true;
            return true;
        }

        if (bytes[..4].SequenceEqual(PngMagic))
        {
            mimeType = "image/png";
            return true;
        }

        if (bytes[..3].SequenceEqual(JpegMagic))
        {
            mimeType = "image/jpeg";
            return true;
        }

        if (bytes.Length >= 12 && bytes[..4].SequenceEqual(RiffMagic) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            mimeType = "image/webp";
            return true;
        }

        if (bytes[..4].SequenceEqual(TiffLeMagic) || bytes[..4].SequenceEqual(TiffBeMagic))
        {
            mimeType = "image/tiff";
            return true;
        }

        return false;
    }
}
