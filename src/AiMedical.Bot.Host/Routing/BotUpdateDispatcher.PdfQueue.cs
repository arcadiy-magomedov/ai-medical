using System.Diagnostics.CodeAnalysis;
using AiMedical.Bot.Host.Transport;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.ControlPlane;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;
using Microsoft.Extensions.Logging;

namespace AiMedical.Bot.Host.Routing;

internal sealed partial class BotUpdateDispatcher
{
    private readonly Lock _pdfLock = new();
    private readonly Dictionary<(Guid Owner, long Chat, int Thread), List<PdfUpload>> _pdfUploads = [];
    private readonly AsyncLocal<PdfTurn?> _pdfTurn = new();

    private sealed class PdfUpload
    {
        internal Guid? PatientId { get; set; }
        internal Guid? DocumentId { get; set; }
        internal bool NeedsConfirmation { get; set; }
        internal bool Finished { get; set; }
    }

    private sealed record PdfTurn(Guid Owner, PdfUpload? Upload, PdfUpload[] Required, string Locale);

    // Called under the ingress gate, after authorization, deduplication and elicitation handling.
    // Snapshot the predecessors now: uploads arriving after the question must not hold it up.
    private PdfTurn? TrackPdfTurn(BotInboundUpdate update, AccountRecord account)
    {
        bool pdf = update.DocumentAttachment is { IsPhotoAttachment: false } attachment
            && (string.Equals(attachment.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase)
                || attachment.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
        if ((!pdf && update.DocumentAttachment is not null) || update.CallbackData is not null || update.WebAppDataJson is not null)
        {
            return null;
        }

        var key = (account.UserId, update.ChatId, update.MessageThreadId);
        lock (_pdfLock)
        {
            if (!_pdfUploads.TryGetValue(key, out List<PdfUpload>? uploads))
            {
                if (!pdf)
                {
                    return null;
                }

                _pdfUploads[key] = uploads = [];
            }

            string text = update.Text?.Trim() ?? string.Empty;
            bool question = text.Length > 0 && !text.StartsWith('/') && !BotNaturalIntentRouter.IsCancellation(text)
                && !BotNaturalIntentRouter.IsExtractionConfirmation(text) && !BotNaturalIntentRouter.IsExtractionRejection(text)
                && !HasActiveWizardForThread(update.ChatId, update.MessageThreadId) && ClinicalDialoguePolicy.GetSocialReply(text) is null;
            if (!pdf && !question)
            {
                return null;
            }

            string locale = ResolveTurnLocaleAndPersistenceCue(update, account.PreferredLanguageTag).DetectedLocale;
            PdfUpload? upload = null;
            if (pdf)
            {
                upload = new PdfUpload();
                uploads.Add(upload);
            }

            return new PdfTurn(account.UserId, upload, question ? [.. uploads] : [], locale);
        }
    }

    private async Task ExecutePdfTurnAsync(BotInboundUpdate update, QueuedChatTurn turn, PdfTurn pdf, CancellationToken ct)
    {
        _pdfTurn.Value = pdf;
        using var noticeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task notice = pdf.Required.Length > 0
            ? AcknowledgePdfQuestionAsync(update, pdf.Locale, noticeCts.Token)
            : Task.CompletedTask;
        try
        {
            await ExecuteQueuedTurnWithTelemetryAsync(update.UpdateId, turn, ct).ConfigureAwait(false);
        }
        finally
        {
            if (pdf.Upload is { } upload)
            {
                lock (_pdfLock)
                {
                    upload.Finished = true;
                    var key = (pdf.Owner, update.ChatId, update.MessageThreadId);
                    if (_pdfUploads[key].TrueForAll(static item => item.Finished))
                    {
                        _ = _pdfUploads.Remove(key);
                    }
                }
            }

            await noticeCts.CancelAsync().ConfigureAwait(false);
            await notice.ConfigureAwait(false);
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed progress message must not strand the turn lease or prevent the answer.")]
    private async Task AcknowledgePdfQuestionAsync(BotInboundUpdate update, string locale, CancellationToken ct)
    {
        try
        {
            IReadOnlyList<string> urgent = ClinicalRedFlagDetector.ScreenImmediateSymptoms(update.Text);
            string message = urgent.Count > 0
                ? SafetyDisclaimers.GetEmergencyClinicalBanner(locale, urgent)
                : BotLocalizedTextCatalog.PdfQuestionReceived(locale);
            _ = await ActiveTransport.SendTextMessageAsync(update.ChatId, update.MessageThreadId,
                message, protectContent: true, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The answer finished before the receipt, or the host is stopping.
        }
        catch (Exception ex)
        {
            LogPdfReceiptFailure(_logger, ex.GetType().Name);
        }
    }

    private void RecordPdfOutcome(Guid patientId, Guid? documentId, bool needsConfirmation)
    {
        if (_pdfTurn.Value?.Upload is { } upload)
        {
            upload.PatientId = patientId;
            upload.DocumentId = documentId;
            upload.NeedsConfirmation = needsConfirmation;
        }
    }

    private Guid[] GetQuestionDocumentIds(Guid userId, Guid patientId) =>
        _pdfTurn.Value is { } pdf && pdf.Owner == userId
            ? [.. pdf.Required.Where(item => item.PatientId == patientId && !item.NeedsConfirmation)
                .Select(static item => item.DocumentId).OfType<Guid>().Distinct()]
            : [];

    private async Task<bool> IsPdfAnswerBlockedAsync(BotInboundUpdate update, PatientProfile patient, string locale, CancellationToken ct)
    {
        if (_pdfTurn.Value is not { Required.Length: > 0 } pdf
            || Array.TrueForAll(pdf.Required, item => item.PatientId == patient.PatientId && item.DocumentId.HasValue && !item.NeedsConfirmation)
            || ClinicalRedFlagDetector.Detect(update.Text, patient.GetCurrentAge(_timeProvider)).HasAcuteSymptomRedFlag)
        {
            return false;
        }

        bool confirm = Array.Exists(pdf.Required, item => item.PatientId == patient.PatientId && item.NeedsConfirmation);
        _ = await ActiveTransport.SendTextMessageAsync(update.ChatId, update.MessageThreadId,
            BotLocalizedTextCatalog.PdfQuestionIncomplete(locale, confirm), protectContent: true, ct: ct).ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(EventId = 2191, Level = LogLevel.Warning, Message = "Could not acknowledge a queued PDF question ({ExceptionType}).")]
    private static partial void LogPdfReceiptFailure(ILogger logger, string exceptionType);
}
