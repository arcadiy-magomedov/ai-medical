using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiMedical.Bot.Host.Transport;
using AiMedical.ClinicalEngine.ReferenceRanges;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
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

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal clinical turn router binding verified patient, route, locale, and timestamp.")]
    private async Task HandleClinicalTopicTurnAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        TopicPatientRouteRecord activeRoute,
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

        if (StartsWithCommand(trimmedText, "/chart"))
        {
            string analyteQuery = ExtractCommandArguments(trimmedText, "/chart");
            await RenderAndSendClinicalBiomarkerChartAsync(update.ChatId, activeRoute.MessageThreadId, activePatient, clinicalScope, analyteQuery, detectedLocale, nowUtc, ct)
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
            await RunClinicalConsultationTurnAsync(update.ChatId, activeRoute.MessageThreadId, senderUserId, activePatient, clinicalScope, trimmedText, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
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
            detectedTurnLanguage: detectedLocale);
        return new SqlitePatientClinicalScope(executionScope, _connectionFactory);
    }

    private Task<int> SendTrainerCommandInClinicalTopicHintAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string hint = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "ℹ️ Для работы с дневником тренировок отправьте /trainer start или перейдите в выделенную тему 🏋️ Personal Trainer.",
            LanguageMirroringService.CzechLocale => "ℹ️ Pro tréninkový deník odešlete /trainer start nebo přejděte do vyhrazeného tématu 🏋️ Personal Trainer.",
            _ => "ℹ️ Send /trainer start to open your dedicated 🏋️ Personal Trainer Topic for training goals, routines, and progress charts.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, hint, ct: ct);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal clinical consultation helper forwarding verified thread, patient, scope, and clock.")]
    private async Task RunClinicalConsultationTurnAsync(
        long chatId,
        int threadId,
        long senderUserId,
        PatientProfile activePatient,
        SqlitePatientClinicalScope clinicalScope,
        string trimmedText,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ExactClinicalAge currentAge = activePatient.GetCurrentAge(_timeProvider);
        string headerLine = BotLocalizedTextCatalog.FormatPatientContextHeader(detectedLocale, activePatient, currentAge, TopicPurpose.Clinical);
        IElicitationBridge elicitationBridge = _elicitationCoordinator.CreateScopedBridge(_transport, chatId, threadId, senderUserId, headerLine);

        ClinicalTurnResultDto turnResult = await _clinicalOrchestrator
            .ExecuteTurnAsync(clinicalScope, trimmedText, elicitationBridge, ct)
            .ConfigureAwait(false);

        string formattedReply = FormatClinicalTurnReply(activePatient, currentAge, turnResult, detectedLocale);
        _ = await _transport.SendTextMessageAsync(chatId, threadId, formattedReply, protectContent: true, ct: ct).ConfigureAwait(false);

        if (turnResult.Advice.RequestedCharts is { Count: > 0 } requestedCharts)
        {
            foreach (ClinicalChartRequestDto chartReq in requestedCharts)
            {
                if (chartReq.LoincCode is LoincCode reqLoinc)
                {
                    await RenderAndSendClinicalBiomarkerChartAsync(chatId, threadId, activePatient, clinicalScope, reqLoinc.Value, detectedLocale, nowUtc, ct)
                        .ConfigureAwait(false);
                }
            }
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

    private Task<int> SendUploadSizeExceededReplyAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string tooLarge = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "⚠️ Файл превышает лимит Telegram Bot API (20 МБ). Загрузите оригинальный цифровой PDF меньшего размера.",
            LanguageMirroringService.CzechLocale => "⚠️ Soubor překračuje limit Telegram Bot API (20 MB). Nahrajte prosím menší digitální PDF.",
            _ => "⚠️ File exceeds the 20 MB Telegram Bot API limit. Please upload a smaller digital PDF.",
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
        if (!TryDetectSupportedMimeType(rawBytes, out string verifiedMimeType, out bool isPdf))
        {
            await SendUnsupportedAttachmentReplyAsync(update.ChatId, update.MessageThreadId, detectedLocale, ct).ConfigureAwait(false);
            return;
        }

        string sha256Hex = Convert.ToHexStringLower(SHA256.HashData(rawBytes));
        if (await IsDuplicateDocumentAsync(clinicalScope, sha256Hex, update.ChatId, update.MessageThreadId, activePatient.DisplayName, detectedLocale, ct).ConfigureAwait(false))
        {
            return;
        }

        EncryptedBlobDescriptor savedBlob = await SealRawAttachmentToVaultAsync(account.UserId, activePatient.PatientId, rawBytes, sha256Hex, nowUtc, ct)
            .ConfigureAwait(false);

        if (update.MessageId is int uploadMsgId)
        {
            await _transport.DeleteMessageIfPossibleAsync(update.ChatId, uploadMsgId, ct).ConfigureAwait(false);
        }

        await ExtractAndEvaluateIdentityAsync(update, senderUserId, account, activePatient, attachment, rawBytes, isPdf, verifiedMimeType, savedBlob, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    private Task<int> SendUnsupportedAttachmentReplyAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string unsupported = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "⚠️ Поддерживаются только клинические документы PDF и изображения (PNG, JPEG, WebP, TIFF).",
            LanguageMirroringService.CzechLocale => "⚠️ Podporovány jsou pouze klinické dokumenty PDF a snímky (PNG, JPEG, WebP, TIFF).",
            _ => "⚠️ Only clinical PDF documents and images (PNG, JPEG, WebP, TIFF) are supported.",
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
            LanguageMirroringService.RussianLocale => $"ℹ️ Этот документ уже сохранён в медицинском хранилище профиля {displayName}.",
            LanguageMirroringService.CzechLocale => $"ℹ️ Tento dokument je již uložen v trezoru pacienta {displayName}.",
            _ => $"ℹ️ This document is already stored in {displayName}'s encrypted medical vault.",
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

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal extraction and 5-branch identity router.")]
    private async Task ExtractAndEvaluateIdentityAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        BotDocumentAttachment attachment,
        byte[] rawBytes,
        bool isPdf,
        string verifiedMimeType,
        EncryptedBlobDescriptor savedBlob,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        ExtractedClinicalPdfDocument extracted = isPdf
            ? await _pdfExtractor.ExtractAsync(rawBytes, ct).ConfigureAwait(false)
            : CreateEmptyImageExtraction(detectedLocale);

        IReadOnlyList<PatientProfile> householdPatients = await _medicalVault
            .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
            .ConfigureAwait(false);

        DocumentIdentityCheckResult identityCheck = PdfPatientIdentityEvaluator.Evaluate(
            activePatient,
            householdPatients,
            extracted.ExtractedHeaderName,
            extracted.ExtractedHeaderDateOfBirth);

        string safeFilename = string.IsNullOrWhiteSpace(attachment.FileName) ? "document.pdf" : attachment.FileName.Trim();

        if (identityCheck.CanCommitDirectlyToActivePatient)
        {
            await CommitVerifiedUploadAndNotifyAsync(account, activePatient, update.ChatId, update.MessageThreadId, savedBlob, verifiedMimeType, safeFilename, extracted, DocumentIdentityMatchMode.ExactMatch, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
            return;
        }

        await QuarantineUploadAndPromptResolutionAsync(update, senderUserId, account, activePatient, householdPatients, savedBlob, verifiedMimeType, safeFilename, extracted, identityCheck, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal verified document commit and notification helper.")]
    private async Task CommitVerifiedUploadAndNotifyAsync(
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
        CancellationToken ct)
    {
        Guid documentId = UuidV7.NewUuidV7(nowUtc);
        IReadOnlyList<LabObservationRecord> observations = await NormalizeExtractedLabObservationsAsync(extracted, targetPatient, documentId, nowUtc, ct)
            .ConfigureAwait(false);

        ClinicalDocumentRecord documentRecord = BuildVerifiedDocumentRecord(documentId, targetPatient.PatientId, savedBlob, mimeType, originalFilename, extracted, observations.Count, matchMode, nowUtc);
        await _medicalVault.CommitVerifiedDocumentWithObservationsAsync(account.UserId, documentRecord, observations, ct).ConfigureAwait(false);
        await AppendDocumentVerifiedAuditAsync(account.UserId, chatId, targetThreadId, targetPatient.PatientId, matchMode, nowUtc, ct).ConfigureAwait(false);

        ExactClinicalAge age = targetPatient.GetCurrentAge(_timeProvider);
        string summaryText = FormatDocumentIngestionSummary(targetPatient, age, observations, locale);
        LoincCode? primaryLoinc = observations.Select(static o => o.LoincCode).FirstOrDefault(static c => c is not null);
        IReadOnlyList<IReadOnlyList<BotInlineButton>>? chartButtons = primaryLoinc is null
            ? null
            : [[new BotInlineButton(TrendChartButtonLabel(locale), $"chart:{primaryLoinc.Value}")]];

        _ = await _transport.SendTextMessageAsync(chatId, targetThreadId, summaryText, inlineKeyboard: chartButtons, protectContent: true, ct: ct)
            .ConfigureAwait(false);
    }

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
            ExtractionModelId: "DeterministicPdfExtractor/v1",
            ExtractionConfidence: observationCount > 0 ? 0.98m : 0.85m,
            IdentityMatchMode: matchMode,
            ExtractedHeaderName: extracted.ExtractedHeaderName,
            ExtractedHeaderDob: extracted.ExtractedHeaderDateOfBirth,
            IngestedAtUtc: nowUtc);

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
            switch (action)
            {
                case DocumentResolutionAction.RouteToMatchingDependantTopic:
                    PatientProfile? routeTarget = ResolveQuarantineKeyboardRouteTarget(activePatient, matchedDependant, householdPatients, identityCheck);
                    if (routeTarget is not null)
                    {
                        string routeLabel = normalized switch
                        {
                            LanguageMirroringService.RussianLocale => $"↪️ Направить в профиль {routeTarget.DisplayName}",
                            LanguageMirroringService.CzechLocale => $"↪️ Přesměrovat na {routeTarget.DisplayName}",
                            _ => $"↪️ Route to Matching Dependant ({routeTarget.DisplayName})",
                        };
                        rows.Add([new BotInlineButton(routeLabel, $"qdoc:{token8}:route")]);
                    }

                    break;

                case DocumentResolutionAction.CreateNewDependantProfile:
                    string createLabel = normalized switch
                    {
                        LanguageMirroringService.RussianLocale => "➕ Создать нового иждивенца",
                        LanguageMirroringService.CzechLocale => "➕ Vytvořit nového člena domácnosti",
                        _ => "➕ Create New Dependant",
                    };
                    rows.Add([new BotInlineButton(createLabel, $"qdoc:{token8}:newdep")]);
                    break;

                case DocumentResolutionAction.ConfirmAliasForActivePatient when !hardDobConflict:
                    rows.Add([new BotInlineButton($"✅ Confirm Alias ({activePatient.DisplayName})", $"qdoc:{token8}:alias")]);
                    break;

                case DocumentResolutionAction.ConfirmMissingHeaderForActivePatient when !hardDobConflict:
                    rows.Add([new BotInlineButton($"✅ Confirm ({activePatient.DisplayName})", $"qdoc:{token8}:nohdr")]);
                    break;

                case DocumentResolutionAction.DiscardUpload:
                    string discardLabel = normalized switch
                    {
                        LanguageMirroringService.RussianLocale => "🗑 Удалить загрузку",
                        LanguageMirroringService.CzechLocale => "🗑 Zahodit nahrání",
                        _ => "🗑 Discard Upload",
                    };
                    rows.Add([new BotInlineButton(discardLabel, $"qdoc:{token8}:discard")]);
                    break;
            }
        }

        return rows;
    }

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
            LanguageMirroringService.RussianLocale => "🗑 Карантинная загрузка удалена, зашифрованный файл уничтожен.",
            LanguageMirroringService.CzechLocale => "🗑 Karanténní nahrávka byla zahozena a šifrovaný soubor smazán.",
            _ => "🗑 Quarantined upload discarded and encrypted blob deleted.",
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

        string routedNotice = $"↪️ Routed document to {targetPatient.DisplayName} (Topic #{targetThreadId.ToString(CultureInfo.InvariantCulture)}).";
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
        if (extractedDob is DateOnly docDob && docDob != activePatient.DateOfBirth)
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

        await CommitVerifiedUploadAndNotifyAsync(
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

        await EditOrSendCallbackOutcomeAsync(update, $"✅ Confirmed for {activePatient.DisplayName}.", ct).ConfigureAwait(false);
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
        if (activePatient.VerifiedNameAliases.Contains(candidateAlias, StringComparer.OrdinalIgnoreCase))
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
        if (_blobStore is AesGcmEncryptedBlobStore aesStore)
        {
            return await aesStore.ResealForPatientAsync(
                userId,
                sourcePatientId,
                targetPatientId,
                blobId,
                sha256Hex,
                nowUtc,
                ct).ConfigureAwait(false);
        }

        Stream plaintextStream = await _blobStore
            .OpenDecryptedReadAsync(userId, sourcePatientId, blobId, sha256Hex, ct)
            .ConfigureAwait(false);
        await using (plaintextStream.ConfigureAwait(false))
        {
            return await _blobStore.SaveEncryptedAsync(
                new SaveEncryptedBlobRequest(
                    UserId: userId,
                    PatientId: targetPatientId,
                    BlobId: blobId,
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
            ExactClinicalAge obsAge = obsDate >= patient.DateOfBirth
                ? ExactClinicalAge.FromBirthDate(patient.DateOfBirth, obsDate)
                : new ExactClinicalAge(0, 0, 0, 0, PediatricStratum.Neonate);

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
        if (route is null || route.UserId != account.UserId || route.TopicPurpose != TopicPurpose.Clinical)
        {
            return;
        }

        PatientProfile? patient = await _medicalVault.GetPatientByIdAsync(account.UserId, route.PatientId, ct).ConfigureAwait(false);
        if (patient is null)
        {
            return;
        }

        PatientExecutionScope execScope = new(
            account.UserId,
            patient.PatientId,
            patient.Relationship,
            update.ChatId,
            route.MessageThreadId,
            patient.DateOfBirth,
            patient.SexAtBirth,
            locale);
        SqlitePatientClinicalScope clinicalScope = new(execScope, _connectionFactory);

        string analyteArg = data["chart:".Length..];
        await RenderAndSendClinicalBiomarkerChartAsync(
            update.ChatId,
            route.MessageThreadId,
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
        IReadOnlyList<LabObservationRecord> allLabs = await clinicalScope
            .GetLabObservationsAsync(loincFilter: null, fromUtc: null, toUtc: null, maxResults: 500, ct)
            .ConfigureAwait(false);

        (LoincCode? targetLoinc, List<LabObservationRecord> series) = await ResolveChartSeriesAsync(allLabs, analyteQuery, locale, ct)
            .ConfigureAwait(false);

        if (targetLoinc is null || series.Count == 0)
        {
            await SendEmptyBiomarkerChartNoticeAsync(chatId, messageThreadId, locale, ct).ConfigureAwait(false);
            return;
        }

        ExactClinicalAge age = ExactClinicalAge.FromBirthDate(patient.DateOfBirth, nowUtc);
        string normalizedLocale = LanguageMirroringService.NormalizeLocale(locale);
        ClinicalBiomarkerChartSpecDto spec = BuildBiomarkerChartSpec(patient, age, targetLoinc, series, normalizedLocale);

        ReadOnlyMemory<byte> pngBytes = await _clinicalChartRenderer
            .RenderBiomarkerChartPngAsync(spec, ct)
            .ConfigureAwait(false);

        string analyteTitle = series[0].CanonicalAnalyteNameEn ?? series[0].RawAnalyteName;
        string disclaimer = SafetyDisclaimers.GetClinicalDisclaimer(normalizedLocale, age.IsPediatric);
        string caption = $"📈 {patient.DisplayName} · {analyteTitle} ({spec.CanonicalUnit.Value}, LOINC {targetLoinc.Value})\n{disclaimer}";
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
            LanguageMirroringService.RussianLocale => "ℹ️ Числовые лабораторные наблюдения для построения графика по выбранному показателю пока не найдены.",
            LanguageMirroringService.CzechLocale => "ℹ️ Pro zadaný analyt zatím nejsou v trezoru uloženy žádné číselné laboratorní hodnoty.",
            _ => "ℹ️ No quantitative laboratory observations were found for the requested analyte to render a trend chart.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, emptyMsg, ct: ct);
    }

    private static ClinicalBiomarkerChartSpecDto BuildBiomarkerChartSpec(
        PatientProfile patient,
        ExactClinicalAge age,
        LoincCode targetLoinc,
        List<LabObservationRecord> series,
        string normalizedLocale)
    {
        UcumUnit canonicalUnit = series[0].CanonicalUcumUnit ?? new UcumUnit("1");
        string analyteTitle = series[0].CanonicalAnalyteNameEn ?? series[0].RawAnalyteName;
        List<ClinicalBiomarkerChartPointDto> points = [];
        int segmentIdx = 0;
        AssayMethodology? previousMethod = series[0].AssayMethodology;

        for (int i = 0; i < series.Count; i++)
        {
            LabObservationRecord obs = series[i];
            if (obs.NumericValueCanonical is not decimal value)
            {
                continue;
            }

            if (i > 0 && obs.AssayMethodology != previousMethod)
            {
                segmentIdx++;
                previousMethod = obs.AssayMethodology;
            }

            points.Add(new ClinicalBiomarkerChartPointDto(obs.SpecimenCollectedAtUtc, value, obs.EvaluatedAbnormalFlag, segmentIdx));
        }

        List<ClinicalReferenceBandSegmentDto> bands = [];
        DateTimeOffset minTime = points[0].ObservedAtUtc;
        DateTimeOffset maxTime = points[^1].ObservedAtUtc == minTime ? minTime.AddDays(1) : points[^1].ObservedAtUtc;
        LabObservationRecord latestObs = series[^1];
        if (latestObs.EffectiveReferenceRangeLow.HasValue || latestObs.EffectiveReferenceRangeHigh.HasValue)
        {
            bands.Add(new ClinicalReferenceBandSegmentDto(minTime.AddDays(-1), maxTime.AddDays(1), latestObs.EffectiveReferenceRangeLow, latestObs.EffectiveReferenceRangeHigh, "Ref"));
        }

        string xAxis = string.Equals(normalizedLocale, LanguageMirroringService.RussianLocale, StringComparison.Ordinal) ? "Дата" : "Date";
        return new ClinicalBiomarkerChartSpecDto(
            LoincCode: targetLoinc,
            CanonicalUnit: canonicalUnit,
            TitleLocalized: $"{analyteTitle} — Longitudinal Trend",
            SubtitleLocalized: $"{patient.DisplayName} ({age.Years.ToString(CultureInfo.InvariantCulture)}y · {age.Mode})",
            XAxisLabelLocalized: xAxis,
            YAxisLabelLocalized: $"{analyteTitle} ({canonicalUnit.Value})",
            LocaleTag: normalizedLocale,
            Points: points,
            ReferenceBands: bands);
    }

    private async Task<(LoincCode? Loinc, List<LabObservationRecord> Series)> ResolveChartSeriesAsync(
        IReadOnlyList<LabObservationRecord> allLabs,
        string analyteQuery,
        string locale,
        CancellationToken ct)
    {
        List<LabObservationRecord> quantitative = allLabs
            .Where(static o => o.NumericValueCanonical.HasValue && o.LoincCode is not null)
            .ToList();
        if (quantitative.Count == 0)
        {
            return (null, []);
        }

        LoincCode? resolvedLoinc = null;
        if (!string.IsNullOrWhiteSpace(analyteQuery))
        {
            if (LoincCode.TryParse(analyteQuery.Trim(), out LoincCode? directLoinc))
            {
                resolvedLoinc = directLoinc;
            }
            else
            {
                AnalyteCatalogMatch? match = await _catalog
                    .LookupAnalyteAsync(analyteQuery.Trim(), specimenMatrixHint: null, languageTagHint: locale, ct)
                    .ConfigureAwait(false);
                resolvedLoinc = match?.LoincCode;
            }

            if (resolvedLoinc is null)
            {
                LabObservationRecord? fuzzy = quantitative.LastOrDefault(
                    o => (o.CanonicalAnalyteNameEn?.Contains(analyteQuery, StringComparison.OrdinalIgnoreCase) ?? false)
                         || o.RawAnalyteName.Contains(analyteQuery, StringComparison.OrdinalIgnoreCase));
                resolvedLoinc = fuzzy?.LoincCode;
            }
        }
        else
        {
            resolvedLoinc = quantitative[^1].LoincCode;
        }

        if (resolvedLoinc is null)
        {
            return (null, []);
        }

        List<LabObservationRecord> filtered = quantitative
            .Where(o => o.LoincCode == resolvedLoinc)
            .OrderBy(static o => o.SpecimenCollectedAtUtc)
            .ToList();

        return filtered.Count > 0 ? (resolvedLoinc, filtered) : (null, []);
    }

    private static string FormatDocumentIngestionSummary(
        PatientProfile patient,
        ExactClinicalAge age,
        IReadOnlyList<LabObservationRecord> observations,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        string header = BotLocalizedTextCatalog.FormatPatientContextHeader(normalized, patient, age, TopicPurpose.Clinical);
        StringBuilder sb = new();
        sb.AppendLine(header);

        string obsCountText = observations.Count.ToString(CultureInfo.InvariantCulture);
        string summaryLine = normalized switch
        {
            LanguageMirroringService.RussianLocale => $"✅ Документ проверен (Имя + ДР подтверждены) и сохранён. Извлечено лабораторных показателей: {obsCountText}.",
            LanguageMirroringService.CzechLocale => $"✅ Dokument byl ověřen (jméno + datum narození souhlasí) a uložen. Extrahováno laboratorních položek: {obsCountText}.",
            _ => $"✅ Clinical document verified (Name + DOB matched) and committed. Normalized laboratory observations: {obsCountText}.",
        };
        sb.AppendLine(summaryLine);

        foreach (LabObservationRecord obs in observations.Take(8))
        {
            string label = obs.CanonicalAnalyteNameEn ?? obs.RawAnalyteName;
            string val = obs.NumericValueCanonical?.ToString("0.###", CultureInfo.InvariantCulture) ?? obs.QualitativeValue ?? "—";
            string unit = obs.CanonicalUcumUnit?.Value ?? obs.RawUnit ?? string.Empty;
            string flag = obs.EvaluatedAbnormalFlag == LabAbnormalityClassification.Normal ? "✓" : $"⚠️ {obs.EvaluatedAbnormalFlag}";
            sb.AppendLine(CultureInfo.InvariantCulture, $"• {label}: {val} {unit} ({flag})");
        }

        sb.AppendLine();
        sb.Append(SafetyDisclaimers.GetClinicalDisclaimer(normalized, age.IsPediatric));
        return sb.ToString();
    }

    private static string FormatClinicalTurnReply(
        PatientProfile patient,
        ExactClinicalAge age,
        ClinicalTurnResultDto result,
        string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        StringBuilder sb = new();
        sb.AppendLine(BotLocalizedTextCatalog.FormatPatientContextHeader(normalized, patient, age, TopicPurpose.Clinical));

        if (result.Advice.EmergencyEscalationTriggered)
        {
            sb.AppendLine();
            sb.AppendLine(result.Advice.EmergencyEscalationBanner ?? SafetyDisclaimers.GetEmergencyClinicalBanner(normalized, result.RedFlags.TriggerCodes));
        }

        if (result.Advice.PremiseEvaluation is UserPremiseEvaluationDto premise)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"• {premise.ExplanationLocalized}");
        }

        if (result.Advice.Claims.Count > 0)
        {
            sb.AppendLine();
            foreach (ClinicalClaimDto claim in result.Advice.Claims)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"• {claim.Statement}");
            }
        }

        if (result.Advice.ClarifyingQuestions.Count > 0)
        {
            sb.AppendLine();
            foreach (string q in result.Advice.ClarifyingQuestions)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"❓ {q}");
            }
        }

        sb.AppendLine();
        string disclaimer = string.IsNullOrWhiteSpace(result.Advice.DisclaimerText)
            ? SafetyDisclaimers.GetClinicalDisclaimer(normalized, age.IsPediatric)
            : result.Advice.DisclaimerText;
        sb.Append(disclaimer);
        return sb.ToString();
    }

    private static string TrendChartButtonLabel(string locale) =>
        LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "📈 Показать график динамики",
            LanguageMirroringService.CzechLocale => "📈 Zobrazit graf vývoje",
            _ => "📈 View Trend Chart",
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

    private static ExtractedClinicalPdfDocument CreateEmptyImageExtraction(string locale)
    {
        string bcp47 = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "ru-RU",
            LanguageMirroringService.CzechLocale => "cs-CZ",
            _ => "en-US",
        };

        return new ExtractedClinicalPdfDocument(
            ExtractedHeaderName: null,
            ExtractedHeaderDateOfBirth: null,
            WasBirthDateDerivedFromNationalId: false,
            NationalIdentifierRedacted: false,
            DetectedLanguageTag: bcp47,
            SourceFacilityName: null,
            SpecimenCollectedAtUtc: null,
            RedactedLines: [],
            RedactedFullText: string.Empty,
            LabRows: []);
    }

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
