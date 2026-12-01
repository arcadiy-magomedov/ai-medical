namespace AiMedical.Bot.Host.Transport;

/// <summary>
/// Represents an inbound document or photo attachment metadata descriptor prior to any network download.
/// </summary>
/// <param name="FileId">Telegram file identifier used with <c>getFile</c>.</param>
/// <param name="FileName">Original filename or synthesized photo filename.</param>
/// <param name="MimeType">Declared or inferred MIME type (for example, <c>application/pdf</c> or <c>image/jpeg</c>).</param>
/// <param name="FileSizeBytes">Optional reported byte size before download.</param>
/// <param name="IsPhotoAttachment">True when sourced from <c>Message.Photo</c> rather than <c>Message.Document</c>.</param>
internal sealed record BotDocumentAttachment(
    string FileId,
    string FileName,
    string MimeType,
    long? FileSizeBytes = null,
    bool IsPhotoAttachment = false);
