namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Metadata-stripped in-memory clinical or document image attached to a multimodal <see cref="AgentTurnRequest"/>.
/// </summary>
/// <param name="DisplayName">Sanitized, non-identifying display filename (for example, <c>clinical-image-1.jpg</c>).</param>
/// <param name="MimeType">Verified image MIME type (<c>image/jpeg</c>, <c>image/png</c>, <c>image/webp</c>, or <c>image/tiff</c>).</param>
/// <param name="SanitizedBytes">EXIF/XMP/IPTC-stripped pixel container bytes held strictly in memory.</param>
public sealed record AgentImageAttachment(
    string DisplayName,
    string MimeType,
    ReadOnlyMemory<byte> SanitizedBytes);
