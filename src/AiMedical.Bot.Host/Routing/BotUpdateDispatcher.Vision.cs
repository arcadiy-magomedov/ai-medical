using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Observability;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;
using AiMedical.Harness.Abstractions;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using AiMedical.Storage.Ingestion;
using AiMedical.Storage.Pdf;
using AiMedical.Storage.Repositories;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private static readonly string[] _visionDateFormats =
    [
        "yyyy-MM-dd",
        "dd.MM.yyyy",
        "d.M.yyyy",
        "dd/MM/yyyy",
        "MM/dd/yyyy",
    ];

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal sanitized clinical image consultation and document extraction pipeline.")]
    private async Task HandleClinicalImageUploadAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        SqlitePatientClinicalScope clinicalScope,
        byte[] rawBytes,
        string detectedLocale,
        DateTimeOffset nowUtc,
        long ingestStartTs,
        CancellationToken ct)
    {
        if (!PreEgressVisionPrivacyGate.TryStripMetadataInMemory(rawBytes, out byte[] sanitizedBytes, out string cleanMimeType))
        {
            RecordUploadCompletion("unsupported_mime", "application/octet-stream", "not_evaluated", 0, ingestStartTs);
            await SendUnsupportedAttachmentReplyAsync(update.ChatId, update.MessageThreadId, detectedLocale, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            string sha256Hex = Convert.ToHexStringLower(SHA256.HashData(sanitizedBytes));
            string? captionText = update.Text?.Trim();
            if (string.IsNullOrWhiteSpace(captionText)
                && await IsDuplicateDocumentAsync(clinicalScope, sha256Hex, update.ChatId, update.MessageThreadId, activePatient.DisplayName, detectedLocale, ct).ConfigureAwait(false))
            {
                RecordUploadCompletion("duplicate_skipped", cleanMimeType, "duplicate", 0, ingestStartTs);
                return;
            }

            string safeDisplayName = BuildSanitizedImageFileName(cleanMimeType, 1);
            AgentImageAttachment imageAttachment = new(safeDisplayName, cleanMimeType, sanitizedBytes);

            ClinicalDocumentRecord? existingDoc = await FindExistingDocumentByHashAsync(clinicalScope, sha256Hex, ct).ConfigureAwait(false);
            if (existingDoc is not null && !string.IsNullOrWhiteSpace(captionText))
            {
                await DispatchFollowUpVisualTurnOnStoredDocAsync(
                    update, senderUserId, account.UserId, activePatient, existingDoc, imageAttachment, captionText, detectedLocale, nowUtc, ct)
                    .ConfigureAwait(false);
                return;
            }

            ClinicalVisionIntakeResultDto intake = await AnalyzeImagesWithProgressAsync(
                account.UserId, activePatient, clinicalScope, [imageAttachment], captionText, update.ChatId, update.MessageThreadId, detectedLocale, ct)
                .ConfigureAwait(false);

            EncryptedBlobDescriptor savedBlob = await SealRawAttachmentToVaultAsync(
                account.UserId, activePatient.PatientId, sanitizedBytes, sha256Hex, nowUtc, ct).ConfigureAwait(false);

            if (IsDocumentOrDeviceExtraction(intake))
            {
                await CommitOrQuarantineVisionDocumentAsync(
                    update, senderUserId, account, activePatient, savedBlob, cleanMimeType, safeDisplayName, intake, [imageAttachment], detectedLocale, nowUtc, "clinical_image_document", ingestStartTs, ct)
                    .ConfigureAwait(false);
                return;
            }

            RecordUploadCompletion("clinical_image_finding", cleanMimeType, "physical_finding", 1, ingestStartTs);
            await CommitVisualFindingAndRunConsultationAsync(
                update, senderUserId, account, activePatient, savedBlob, cleanMimeType, safeDisplayName, intake, imageAttachment, detectedLocale, nowUtc, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sanitizedBytes);
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Internal scanned PDF raster extraction and Vision-LLM fallback pipeline.")]
    private async Task<bool> TryHandleScannedPdfVisionUploadAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        SqlitePatientClinicalScope clinicalScope,
        BotDocumentAttachment attachment,
        byte[] rawPdfBytes,
        string sha256Hex,
        ExtractedClinicalPdfDocument textExtracted,
        string detectedLocale,
        DateTimeOffset nowUtc,
        long ingestStartTs,
        CancellationToken ct)
    {
        if (textExtracted.LabRows.Count > 0
            || TableRuleExtractor.ExtractPage(textExtracted.RedactedFullText).Readings.Count > 0
            || !PageScanClassifier.TryClassifyPdfPages(rawPdfBytes, out IReadOnlyList<PdfPageScanClassification> pages)
            || pages.Count == 0
            || pages.All(static p => p.Route == PageExtractionRoute.BornDigitalLayer))
        {
            return false;
        }

        IReadOnlyList<(byte[] SanitizedBytes, string MimeType, int PageNumber)> pageImages =
            PageScanClassifier.ExtractSanitizedScanImagesInMemory(rawPdfBytes);
        if (pageImages.Count == 0)
        {
            if (textExtracted.RedactedFullText.Trim().Length >= PageScanClassifier.MinPageTextChars)
            {
                return false;
            }

            RecordUploadCompletion("unreadable_scan", "application/pdf", "not_evaluated", 0, ingestStartTs);
            await SendUnreadableScanReplyAsync(update.ChatId, update.MessageThreadId, detectedLocale, ct).ConfigureAwait(false);
            return true;
        }

        try
        {
            List<AgentImageAttachment> attachments = pageImages
                .Select(static img => new AgentImageAttachment(BuildSanitizedImageFileName(img.MimeType, img.PageNumber), img.MimeType, img.SanitizedBytes))
                .ToList();

            ClinicalVisionIntakeResultDto intake = await AnalyzeImagesWithProgressAsync(
                account.UserId, activePatient, clinicalScope, attachments, update.Text?.Trim(), update.ChatId, update.MessageThreadId, detectedLocale, ct)
                .ConfigureAwait(false);

            EncryptedBlobDescriptor savedBlob = await SealRawAttachmentToVaultAsync(
                account.UserId, activePatient.PatientId, rawPdfBytes, sha256Hex, nowUtc, ct).ConfigureAwait(false);
            string safeFilename = string.IsNullOrWhiteSpace(attachment.FileName) ? "scanned-document.pdf" : attachment.FileName.Trim();

            await CommitOrQuarantineVisionDocumentAsync(
                update, senderUserId, account, activePatient, savedBlob, "application/pdf", safeFilename, intake, attachments, detectedLocale, nowUtc, "scanned_pdf_vision", ingestStartTs, ct)
                .ConfigureAwait(false);
            return true;
        }
        finally
        {
            foreach ((byte[] pageBytes, _, _) in pageImages)
            {
                CryptographicOperations.ZeroMemory(pageBytes);
            }
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Streams live progress while running multimodal vision intake.")]
    private async Task<ClinicalVisionIntakeResultDto> AnalyzeImagesWithProgressAsync(
        Guid userId,
        PatientProfile activePatient,
        SqlitePatientClinicalScope clinicalScope,
        IReadOnlyList<AgentImageAttachment> attachments,
        string? captionText,
        long chatId,
        int threadId,
        string detectedLocale,
        CancellationToken ct)
    {
        IReadOnlySet<string> knownNames = await ResolveKnownPatientNamesAsync(userId, activePatient, ct).ConfigureAwait(false);
        DraftStreamSession draft = await _draftCoordinator
            .StartDraftSessionAsync(ActiveTransport, chatId, threadId, ct)
            .ConfigureAwait(false);
        await using (draft.ConfigureAwait(false))
        {
            return await _clinicalOrchestrator
                .AnalyzeUploadedImagesAsync(clinicalScope, attachments, captionText, knownNames, draft, draft.TurnToken)
                .ConfigureAwait(false);
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Persists verified clinical photo record and executes full multimodal specialist consultation.")]
    private async Task CommitVisualFindingAndRunConsultationAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        EncryptedBlobDescriptor savedBlob,
        string cleanMimeType,
        string safeDisplayName,
        ClinicalVisionIntakeResultDto intake,
        AgentImageAttachment imageAttachment,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        Guid documentId = UuidV7.NewUuidV7(nowUtc);
        string summaryText = string.IsNullOrWhiteSpace(intake.VisualObservationSummary)
            ? "Clinical photograph uploaded for visual evaluation."
            : intake.VisualObservationSummary;

        ClinicalDocumentRecord photoRecord = new(
            DocumentId: documentId,
            PatientId: activePatient.PatientId,
            BlobId: savedBlob.BlobId,
            BlobSha256Hex: savedBlob.PlaintextSha256Hex,
            BlobRelativePath: savedBlob.BlobRelativePath,
            BlobSizeBytes: savedBlob.PlaintextSizeBytes,
            MimeType: cleanMimeType,
            OriginalFilename: safeDisplayName,
            DocumentKind: ClinicalDocumentKind.Other,
            VerificationState: DocumentVerificationState.Verified,
            LanguageTag: MapLocaleToBcp47(detectedLocale),
            SourceFacilityName: null,
            SpecimenOrExamAtUtc: nowUtc,
            ReportedAtUtc: nowUtc,
            ExtractionModelId: "ClinicalVisionIntake/v2",
            ExtractionConfidence: 0.90m,
            IdentityMatchMode: DocumentIdentityMatchMode.ExactMatch,
            ExtractedHeaderName: null,
            ExtractedHeaderDob: null,
            IngestedAtUtc: nowUtc,
            ExtractedRedactedText: summaryText);

        await _medicalVault.CommitVerifiedDocumentWithObservationsAsync(account.UserId, photoRecord, [], ct).ConfigureAwait(false);
        await AppendDocumentVerifiedAuditAsync(account.UserId, update.ChatId, update.MessageThreadId, activePatient.PatientId, DocumentIdentityMatchMode.ExactMatch, nowUtc, ct)
            .ConfigureAwait(false);

        string effectivePrompt = ResolveVisualConsultationPrompt(update.Text, detectedLocale);
        (SpecialistPersonaKind persona, Guid? routeId) = await ResolveActiveThreadPersonaAndRouteAsync(update, account.UserId, ct).ConfigureAwait(false);

        await RunSpecialtyClinicalTurnAsync(
            update.ChatId,
            update.MessageThreadId,
            senderUserId,
            account.UserId,
            activePatient,
            persona,
            effectivePrompt,
            detectedLocale,
            nowUtc,
            ct,
            sourceUpdateId: update.UpdateId,
            routeId: routeId,
            imageAttachments: [imageAttachment],
            attachedBlob: savedBlob,
            attachedBlobMimeType: cleanMimeType).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Evaluates identity guard on photographed/scanned documents, stages HITL readings, and runs optional caption consultation.")]
    private async Task CommitOrQuarantineVisionDocumentAsync(
        BotInboundUpdate update,
        long senderUserId,
        AccountRecord account,
        PatientProfile activePatient,
        EncryptedBlobDescriptor savedBlob,
        string mimeType,
        string safeFilename,
        ClinicalVisionIntakeResultDto intake,
        IReadOnlyList<AgentImageAttachment> attachments,
        string detectedLocale,
        DateTimeOffset nowUtc,
        string ingestionRoute,
        long ingestStartTs,
        CancellationToken ct)
    {
        ExtractedClinicalPdfDocument syntheticExtracted = ToExtractedDocumentMetadata(intake, detectedLocale, nowUtc);
        if (!string.IsNullOrWhiteSpace(syntheticExtracted.ExtractedHeaderName) || syntheticExtracted.ExtractedHeaderDateOfBirth.HasValue)
        {
            IReadOnlyList<PatientProfile> household = await _medicalVault
                .ListHouseholdPatientsAsync(account.UserId, includeArchived: false, ct)
                .ConfigureAwait(false);
            DocumentIdentityCheckResult idCheck = PdfPatientIdentityEvaluator.Evaluate(
                activePatient, household, syntheticExtracted.ExtractedHeaderName, syntheticExtracted.ExtractedHeaderDateOfBirth);
            string branchTag = FormatIdentityGuardBranchTag(idCheck.Branch);
            AiMedicalTelemetry.RecordIdentityGuardBranch(branchTag);
            if (!idCheck.CanCommitDirectlyToActivePatient)
            {
                RecordUploadCompletion("quarantined", mimeType, branchTag, 0, ingestStartTs);
                await QuarantineUploadAndPromptResolutionAsync(
                    update, senderUserId, account, activePatient, household, savedBlob, mimeType, safeFilename, syntheticExtracted, idCheck, detectedLocale, nowUtc, ct)
                    .ConfigureAwait(false);
                return;
            }
        }

        Guid documentId = UuidV7.NewUuidV7(nowUtc);
        List<TableExtractedReadingDraft> readings = MapVisionTableReadings(intake.TableReadings);
        List<ProseExtractedFactDraft> facts = MapVisionProseFacts(intake.ProseFacts);
        int totalExtracted = readings.Count + facts.Count;
        ClinicalDocumentRecord docRecord = BuildVerifiedDocumentRecord(
            documentId, activePatient.PatientId, savedBlob, mimeType, safeFilename, syntheticExtracted, totalExtracted, DocumentIdentityMatchMode.ExactMatch, nowUtc);

        await _medicalVault.CommitVerifiedDocumentWithObservationsAsync(account.UserId, docRecord, [], ct).ConfigureAwait(false);
        await AppendDocumentVerifiedAuditAsync(account.UserId, update.ChatId, update.MessageThreadId, activePatient.PatientId, DocumentIdentityMatchMode.ExactMatch, nowUtc, ct)
            .ConfigureAwait(false);
        RecordUploadCompletion(ingestionRoute, mimeType, "verified_match", totalExtracted, ingestStartTs);

        await StageVisionDraftOrSendSummaryAsync(account, activePatient, update.ChatId, update.MessageThreadId, documentId, syntheticExtracted, readings, facts, detectedLocale, nowUtc, ct)
            .ConfigureAwait(false);

        string? captionQuestion = update.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(captionQuestion) && !captionQuestion.StartsWith('/') && senderUserId > 0)
        {
            (SpecialistPersonaKind persona, Guid? routeId) = await ResolveActiveThreadPersonaAndRouteAsync(update, account.UserId, ct).ConfigureAwait(false);
            await RunSpecialtyClinicalTurnAsync(
                update.ChatId, update.MessageThreadId, senderUserId, account.UserId, activePatient, persona, captionQuestion, detectedLocale, nowUtc, ct,
                sourceUpdateId: update.UpdateId, routeId: routeId, imageAttachments: attachments)
                .ConfigureAwait(false);
        }
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Stages HITL review card when Vision-LLM extracted rows exist or sends document ingestion summary.")]
    private async Task StageVisionDraftOrSendSummaryAsync(
        AccountRecord account,
        PatientProfile patient,
        long chatId,
        int threadId,
        Guid documentId,
        ExtractedClinicalPdfDocument extracted,
        List<TableExtractedReadingDraft> readings,
        List<ProseExtractedFactDraft> facts,
        string locale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (readings.Count > 0 || facts.Count > 0)
        {
            StagedExtractionDraftRecord draft = new(
                ExtractionId: UuidV7.NewUuidV7(nowUtc),
                PatientId: patient.PatientId,
                SourceDocumentId: documentId,
                SourceKind: "vision:intake@v2",
                Status: "awaiting_user_confirmation",
                RequiresHitlConfirmation: true,
                TableReadings: readings,
                ProseFacts: facts,
                CreatedAtUtc: nowUtc);
            _ = await StageAndSendHitlExtractionCardAsync(account, patient, chatId, threadId, draft, locale, ct).ConfigureAwait(false);
            return;
        }

        await SendVerifiedUploadSummaryAsync(patient, chatId, threadId, extracted, [], locale, ct).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "Dispatches follow-up visual question against an already-stored encrypted image document.")]
    private async Task DispatchFollowUpVisualTurnOnStoredDocAsync(
        BotInboundUpdate update,
        long senderUserId,
        Guid userId,
        PatientProfile activePatient,
        ClinicalDocumentRecord existingDoc,
        AgentImageAttachment imageAttachment,
        string captionText,
        string detectedLocale,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        EncryptedBlobDescriptor existingBlob = new(
            existingDoc.BlobId,
            existingDoc.BlobRelativePath,
            existingDoc.BlobSha256Hex,
            existingDoc.BlobSizeBytes,
            existingDoc.BlobSizeBytes,
            existingDoc.IngestedAtUtc);
        (SpecialistPersonaKind persona, Guid? routeId) = await ResolveActiveThreadPersonaAndRouteAsync(update, userId, ct).ConfigureAwait(false);

        await RunSpecialtyClinicalTurnAsync(
            update.ChatId,
            update.MessageThreadId,
            senderUserId,
            userId,
            activePatient,
            persona,
            captionText,
            detectedLocale,
            nowUtc,
            ct,
            sourceUpdateId: update.UpdateId,
            routeId: routeId,
            imageAttachments: [imageAttachment],
            attachedBlob: existingBlob,
            attachedBlobMimeType: imageAttachment.MimeType).ConfigureAwait(false);
    }

    private async Task<(SpecialistPersonaKind Persona, Guid? RouteId)> ResolveActiveThreadPersonaAndRouteAsync(
        BotInboundUpdate update,
        Guid userId,
        CancellationToken ct)
    {
        if (update.DedicatedBotPersona is SpecialistPersonaKind dedicated)
        {
            return (dedicated, null);
        }

        if (update.MessageThreadId <= 0)
        {
            return (SpecialistPersonaKind.GeneralPhysician, null);
        }

        TopicPatientRouteRecord? route = await _controlPlane
            .ResolveActiveTopicRouteAsync(update.ChatId, update.MessageThreadId, ct)
            .ConfigureAwait(false);
        if (route is null || route.UserId != userId)
        {
            return (SpecialistPersonaKind.GeneralPhysician, null);
        }

        return (SpecialistPersonaRegistry.GetByPurpose(route.TopicPurpose).PersonaKind, route.RouteId);
    }

    private static async Task<ClinicalDocumentRecord?> FindExistingDocumentByHashAsync(
        SqlitePatientClinicalScope clinicalScope,
        string sha256Hex,
        CancellationToken ct)
    {
        IReadOnlyList<ClinicalDocumentRecord> docs = await clinicalScope.GetClinicalDocumentsAsync(200, ct).ConfigureAwait(false);
        return docs.FirstOrDefault(d => string.Equals(d.BlobSha256Hex, sha256Hex, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDocumentOrDeviceExtraction(ClinicalVisionIntakeResultDto intake) =>
        intake.ImageKind == ClinicalVisionImageKind.ClinicalDocumentOrDevice
        && ((intake.TableReadings?.Count ?? 0) > 0
            || (intake.ProseFacts?.Count ?? 0) > 0
            || !string.IsNullOrWhiteSpace(intake.ExtractedHeaderName)
            || !string.IsNullOrWhiteSpace(intake.ExtractedHeaderDateOfBirthIso));

    private static ExtractedClinicalPdfDocument ToExtractedDocumentMetadata(
        ClinicalVisionIntakeResultDto intake,
        string fallbackLocale,
        DateTimeOffset nowUtc)
    {
        DateOnly? headerDob = TryParseVisionDate(intake.ExtractedHeaderDateOfBirthIso);
        DateOnly? specimenDate = TryParseVisionDate(intake.SpecimenOrExamDateIso);
        DateTimeOffset? specimenUtc = specimenDate.HasValue
            ? new DateTimeOffset(specimenDate.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : nowUtc;
        string langTag = string.IsNullOrWhiteSpace(intake.DetectedLanguageTag)
            ? MapLocaleToBcp47(fallbackLocale)
            : intake.DetectedLanguageTag.Trim();

        return new ExtractedClinicalPdfDocument(
            ExtractedHeaderName: string.IsNullOrWhiteSpace(intake.ExtractedHeaderName) ? null : intake.ExtractedHeaderName.Trim(),
            ExtractedHeaderDateOfBirth: headerDob,
            WasBirthDateDerivedFromNationalId: false,
            NationalIdentifierRedacted: false,
            DetectedLanguageTag: langTag,
            SourceFacilityName: intake.SourceFacilityName,
            SpecimenCollectedAtUtc: specimenUtc,
            RedactedLines: string.IsNullOrWhiteSpace(intake.VisualObservationSummary) ? [] : [intake.VisualObservationSummary],
            RedactedFullText: intake.VisualObservationSummary ?? string.Empty,
            LabRows: []);
    }

    private static List<TableExtractedReadingDraft> MapVisionTableReadings(IReadOnlyList<VisionExtractedReadingDto>? raw) =>
        raw?
            .Select((r, idx) => new TableExtractedReadingDraft(
                PageNumber: Math.Max(1, r.PageNumber),
                RowIndex: idx,
                PanelHeadingText: r.PanelHeadingText,
                NameText: r.NameText,
                ValueText: r.ValueText,
                UnitText: r.UnitText,
                RefRangeText: r.RefRangeText,
                PrintedFlagText: r.PrintedFlagText,
                RowDate: TryParseVisionDate(r.RowDateIso)))
            .ToList() ?? [];

    private static List<ProseExtractedFactDraft> MapVisionProseFacts(IReadOnlyList<VisionExtractedFactDto>? raw) =>
        raw?
            .Select(f => new ProseExtractedFactDraft(
                Kind: f.Kind,
                VerbatimQuote: f.VerbatimQuote,
                NameText: f.NameText,
                ValueText: f.ValueText,
                UnitText: f.UnitText,
                Polarity: f.Polarity,
                EventDate: TryParseVisionDate(f.EventDateIso),
                PageNumber: Math.Max(1, f.PageNumber)))
            .ToList() ?? [];

    private static DateOnly? TryParseVisionDate(string? rawDate)
    {
        if (string.IsNullOrWhiteSpace(rawDate))
        {
            return null;
        }

        string trimmed = rawDate.Trim();
        if (DateOnly.TryParseExact(trimmed, _visionDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly exact))
        {
            return exact;
        }

        return DateOnly.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed)
            ? parsed
            : null;
    }

    private static string ResolveVisualConsultationPrompt(string? rawText, string locale)
    {
        string trimmed = rawText?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(trimmed) && !trimmed.StartsWith('/'))
        {
            return trimmed;
        }

        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        return normalized switch
        {
            LanguageMirroringService.EnglishLocale =>
                "Please examine the attached photo, describe any clinically relevant visible findings or limitations of the image, ask clarifying questions about symptoms and onset, and advise on safe next steps.",
            LanguageMirroringService.RussianLocale =>
                "Пожалуйста, осмотрите прикреплённое фото, опишите клинически значимые видимые изменения или ограничения снимка, задайте уточняющие вопросы о симптомах и давности и подскажите безопасные дальнейшие шаги.",
            LanguageMirroringService.CzechLocale =>
                "Prosím prohlédněte přiloženou fotografii, popište klinicky významné viditelné nálezy nebo omezení snímku, položte doplňující otázky k příznakům a trvání a doporučte bezpečný další postup.",
            LanguageMirroringService.UkrainianLocale =>
                "Будь ласка, огляньте прикріплене фото, опишіть клінічно значущі видимі зміни або обмеження знімка, поставте уточнювальні запитання про симптоми та порадьте безпечні подальші кроки.",
            LanguageMirroringService.GermanLocale =>
                "Bitte prüfen Sie das beigefügte Foto, beschreiben Sie klinisch relevante sichtbare Befunde sowie Bildgrenzen, stellen Sie Rückfragen zu Symptomen und empfehlen Sie sichere nächste Schritte.",
            LanguageMirroringService.SpanishLocale =>
                "Por favor examine la foto adjunta, describa los hallazgos visibles clínicamente relevantes y las limitaciones de la imagen, formule preguntas sobre los síntomas e indique los siguientes pasos seguros.",
            LanguageMirroringService.FrenchLocale =>
                "Veuillez examiner la photo jointe, décrire les éléments cliniques visibles et les limites de l'image, poser des questions sur les symptômes et indiquer les prochaines étapes sûres.",
            LanguageMirroringService.PolishLocale =>
                "Proszę ocenić załączone zdjęcie, opisać istotne klinicznie widoczne zmiany oraz ograniczenia obrazu, zadać pytania o objawy i wskazać bezpieczne dalsze kroki.",
            LanguageMirroringService.ItalianLocale =>
                "Per favore esamini la foto allegata, descriva i reperti visibili clinicamente rilevanti e i limiti dell'immagine, ponga domande sui sintomi e indichi i passi successivi sicuri.",
            LanguageMirroringService.PortugueseLocale =>
                "Por favor examine a foto anexada, descreva os achados visíveis clinicamente relevantes e as limitações da imagem, faça perguntas sobre os sintomas e oriente próximos passos seguros.",
            _ =>
                $"\"Examine attached clinical photo and advise safe next steps in '{normalized}'.\"",
        };
    }

    private static string BuildSanitizedImageFileName(string mimeType, int index)
    {
        string ext = mimeType switch
        {
            "image/png" => "png",
            "image/webp" => "webp",
            "image/tiff" => "tiff",
            _ => "jpg",
        };
        return string.Create(CultureInfo.InvariantCulture, $"clinical-image-{index}.{ext}");
    }

    private static string MapLocaleToBcp47(string locale)
    {
        string normalized = LanguageMirroringService.NormalizeLocale(locale);
        return normalized switch
        {
            LanguageMirroringService.EnglishLocale => "en-US",
            LanguageMirroringService.RussianLocale => "ru-RU",
            LanguageMirroringService.CzechLocale => "cs-CZ",
            LanguageMirroringService.UkrainianLocale => "uk-UA",
            LanguageMirroringService.GermanLocale => "de-DE",
            LanguageMirroringService.SpanishLocale => "es-ES",
            LanguageMirroringService.FrenchLocale => "fr-FR",
            LanguageMirroringService.PolishLocale => "pl-PL",
            LanguageMirroringService.ItalianLocale => "it-IT",
            LanguageMirroringService.PortugueseLocale => "pt-PT",
            _ => normalized,
        };
    }

    private Task<int> SendUnreadableScanReplyAsync(long chatId, int threadId, string locale, CancellationToken ct)
    {
        string reply = LanguageMirroringService.NormalizeLocale(locale) switch
        {
            LanguageMirroringService.RussianLocale => "В этом файле не удалось извлечь ни текстовый слой, ни изображение страницы. Пожалуйста, отправьте чёткое фото или цифровой PDF.",
            LanguageMirroringService.CzechLocale => "Z tohoto souboru se nepodařilo načíst textovou vrstvu ani snímek stránky. Pošlete prosím čitelnou fotografii nebo digitální PDF.",
            _ => "Could not extract a readable text layer or page image from this file. Please send a clear photo or a digital PDF.",
        };
        return _transport.SendTextMessageAsync(chatId, threadId, reply, protectContent: true, ct: ct);
    }
}
