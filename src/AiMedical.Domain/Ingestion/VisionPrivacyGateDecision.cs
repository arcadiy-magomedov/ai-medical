namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Result of the fail-closed <c>PreEgressVisionPrivacyGate</c> before any external Vision-LLM call (<c>SPEC-10</c> Section 1.4, <c>H1</c>).
/// </summary>
/// <param name="IsEgressPermitted">Whether pixel bytes are permitted to leave the host boundary.</param>
/// <param name="DenialReasonCode">Machine-readable denial code (<c>""</c> when permitted).</param>
/// <param name="SanitizedPixelOnlyBytes">EXIF/XMP/IPTC/comment-stripped image bytes when permitted.</param>
/// <param name="SanitizedMimeType">Verified image MIME type.</param>
public sealed record VisionPrivacyGateDecision(
    bool IsEgressPermitted,
    string DenialReasonCode,
    ReadOnlyMemory<byte> SanitizedPixelOnlyBytes,
    string SanitizedMimeType);
