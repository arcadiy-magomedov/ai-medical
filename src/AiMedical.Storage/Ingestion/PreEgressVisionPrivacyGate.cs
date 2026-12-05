using System.Buffers.Binary;
using System.Net;
using System.Text;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ingestion;
using AiMedical.Storage.Pdf;

namespace AiMedical.Storage.Ingestion;

/// <summary>
/// Fail-closed pre-egress pixel privacy gate (<c>SPEC-10</c> Section 1.4, <c>H1</c>, ADR-008):
/// enforces local identity pre-check, strips EXIF/XMP/IPTC/PNG-text metadata in RAM, and blocks cloud pixel egress
/// unless loopback mode or explicit ZDR user consent is active.
/// </summary>
public static class PreEgressVisionPrivacyGate
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> RiffSignature => "RIFF"u8;
    private static ReadOnlySpan<byte> WebpSignature => "WEBP"u8;
    private static ReadOnlySpan<byte> TiffLittleEndianSignature => [0x49, 0x49, 0x2A, 0x00];
    private static ReadOnlySpan<byte> TiffBigEndianSignature => [0x4D, 0x4D, 0x00, 0x2A];

    /// <summary>
    /// Evaluates whether an image/page raster may be sent to a configured Vision-LLM endpoint and strips metadata in RAM.
    /// </summary>
    /// <param name="rawImageBytes">Raw image bytes (PNG or JPEG).</param>
    /// <param name="activePatient">Active bound patient profile.</param>
    /// <param name="householdPatients">All active household profiles for cross-member collision checks.</param>
    /// <param name="localHeaderName">Optional header name extracted locally before egress.</param>
    /// <param name="localHeaderDob">Optional DOB extracted locally before egress.</param>
    /// <param name="mode">Configured vision egress policy mode (defaults to <see cref="VisionEgressMode.Disabled"/>).</param>
    /// <param name="endpointUri">Configured Vision-LLM endpoint URI, if any.</param>
    /// <param name="userGrantedZdrConsent">Whether the user explicitly approved ZDR vision analysis.</param>
    /// <returns>Fail-closed <see cref="VisionPrivacyGateDecision"/>.</returns>
    public static VisionPrivacyGateDecision EvaluateAndSanitize(
        ReadOnlyMemory<byte> rawImageBytes,
        PatientProfile activePatient,
        IReadOnlyList<PatientProfile> householdPatients,
        string? localHeaderName,
        DateOnly? localHeaderDob,
        VisionEgressMode mode = VisionEgressMode.Disabled,
        Uri? endpointUri = null,
        bool userGrantedZdrConsent = false)
    {
        ArgumentNullException.ThrowIfNull(activePatient);
        ArgumentNullException.ThrowIfNull(householdPatients);

        if (!string.IsNullOrWhiteSpace(localHeaderName) || localHeaderDob.HasValue)
        {
            DocumentIdentityCheckResult idCheck = PdfPatientIdentityEvaluator.Evaluate(activePatient, householdPatients, localHeaderName, localHeaderDob);
            if (idCheck.HasHardDobConflict || idCheck.Branch is DocumentIdentityBranch.HouseholdMemberMismatch or DocumentIdentityBranch.UnknownPersonDobMismatch)
            {
                return Deny("identity_quarantine_pre_egress");
            }
        }

        if (!CheckPolicyGate(mode, endpointUri, userGrantedZdrConsent, out string? policyDenial))
        {
            return Deny(policyDenial!);
        }

        if (!TryStripMetadataInMemory(rawImageBytes.Span, out byte[] sanitized, out string mime))
        {
            return Deny("unsupported_or_corrupt_image_container");
        }

        return new VisionPrivacyGateDecision(true, string.Empty, sanitized, mime);
    }

    private static bool CheckPolicyGate(
        VisionEgressMode mode,
        Uri? endpointUri,
        bool userGrantedZdrConsent,
        out string? denialCode)
    {
        denialCode = null;
        if (mode == VisionEgressMode.Disabled)
        {
            denialCode = "vision_disabled_default";
            return false;
        }

        if (endpointUri is null)
        {
            denialCode = "vision_endpoint_unconfigured";
            return false;
        }

        if (mode == VisionEgressMode.LoopbackOnly)
        {
            if (IsLoopbackUri(endpointUri))
            {
                return true;
            }

            denialCode = "non_loopback_endpoint_rejected";
            return false;
        }

        if (!string.Equals(endpointUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !IsLoopbackUri(endpointUri))
        {
            denialCode = "zdr_requires_https";
            return false;
        }

        if (!userGrantedZdrConsent)
        {
            denialCode = "zdr_user_consent_required";
            return false;
        }

        return true;
    }

    private static bool IsLoopbackUri(Uri uri)
    {
        if (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(uri.Host, out IPAddress? ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>
    /// Strips EXIF/XMP/IPTC/comment segments from JPEG or ancillary text/EXIF chunks from PNG in memory.
    /// </summary>
    /// <param name="raw">Source image bytes.</param>
    /// <param name="sanitized">Metadata-stripped bytes.</param>
    /// <param name="mimeType">Detected MIME type.</param>
    /// <returns><see langword="true"/> if container parsed and stripped cleanly.</returns>
    public static bool TryStripMetadataInMemory(ReadOnlySpan<byte> raw, out byte[] sanitized, out string mimeType)
    {
        if (raw.Length >= 8 && raw[..8].SequenceEqual(PngSignature))
        {
            mimeType = "image/png";
            return TryStripPngAncillaryMetadata(raw, out sanitized);
        }

        if (raw.Length >= 4 && raw[0] == 0xFF && raw[1] == 0xD8)
        {
            mimeType = "image/jpeg";
            return TryStripJpegAppAndCommentSegments(raw, out sanitized);
        }

        if (raw.Length >= 12 && raw[..4].SequenceEqual(RiffSignature) && raw.Slice(8, 4).SequenceEqual(WebpSignature))
        {
            mimeType = "image/webp";
            return TryStripWebpMetadataChunks(raw, out sanitized);
        }

        if (raw.Length >= 8 && (raw[..4].SequenceEqual(TiffLittleEndianSignature) || raw[..4].SequenceEqual(TiffBigEndianSignature)))
        {
            mimeType = "image/tiff";
            sanitized = raw.ToArray();
            return true;
        }

        sanitized = [];
        mimeType = string.Empty;
        return false;
    }

    private static bool TryStripWebpMetadataChunks(ReadOnlySpan<byte> raw, out byte[] sanitized)
    {
        using MemoryStream payload = new(raw.Length);
        payload.Write(WebpSignature);
        int pos = 12;
        bool sawImagePayload = false;

        while (pos + 8 <= raw.Length)
        {
            string fourCc = Encoding.ASCII.GetString(raw.Slice(pos, 4));
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(pos + 4, 4));
            long paddedSize = chunkSize + (chunkSize & 1U);
            if (paddedSize > raw.Length - pos - 8)
            {
                sanitized = [];
                return false;
            }

            if (fourCc is not ("EXIF" or "XMP "))
            {
                WriteSanitizedWebpChunk(raw.Slice(pos, (int)(8 + paddedSize)), fourCc, chunkSize, payload);
                if (fourCc is "VP8 " or "VP8L" or "VP8X")
                {
                    sawImagePayload = true;
                }
            }

            pos += (int)(8 + paddedSize);
        }

        if (!sawImagePayload)
        {
            sanitized = [];
            return false;
        }

        byte[] body = payload.ToArray();
        sanitized = new byte[8 + body.Length];
        RiffSignature.CopyTo(sanitized);
        BinaryPrimitives.WriteUInt32LittleEndian(sanitized.AsSpan(4, 4), (uint)body.Length);
        body.CopyTo(sanitized.AsSpan(8));
        return true;
    }

    private static void WriteSanitizedWebpChunk(
        ReadOnlySpan<byte> fullChunk,
        string fourCc,
        uint chunkSize,
        MemoryStream destination)
    {
        if (string.Equals(fourCc, "VP8X", StringComparison.Ordinal) && chunkSize >= 10 && fullChunk.Length >= 18)
        {
            byte[] copy = fullChunk.ToArray();
            // Clear EXIF (0x08) and XMP (0x04) feature flags in VP8X header byte 0.
            copy[8] &= unchecked((byte)~0x0C);
            destination.Write(copy);
            return;
        }

        destination.Write(fullChunk);
    }

    private static bool TryStripPngAncillaryMetadata(ReadOnlySpan<byte> raw, out byte[] sanitized)
    {
        using MemoryStream ms = new(raw.Length);
        ms.Write(PngSignature);
        int pos = 8;
        bool sawIend = false;

        while (pos + 12 <= raw.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(raw.Slice(pos, 4));
            if (len > (uint)(raw.Length - pos - 12))
            {
                sanitized = [];
                return false;
            }

            string chunkType = Encoding.ASCII.GetString(raw.Slice(pos + 4, 4));
            int totalChunkBytes = (int)len + 12;
            if (!IsSensitivePngChunk(chunkType))
            {
                ms.Write(raw.Slice(pos, totalChunkBytes));
            }

            pos += totalChunkBytes;
            if (string.Equals(chunkType, "IEND", StringComparison.Ordinal))
            {
                sawIend = true;
                break;
            }
        }

        sanitized = sawIend ? ms.ToArray() : [];
        return sawIend;
    }

    private static bool IsSensitivePngChunk(string chunkType) =>
        chunkType is "eXIf" or "tEXt" or "zTXt" or "iTXt" or "tIME";

    private static bool TryStripJpegAppAndCommentSegments(ReadOnlySpan<byte> raw, out byte[] sanitized)
    {
        using MemoryStream ms = new(raw.Length);
        ms.Write([0xFF, 0xD8]);
        int pos = 2;

        while (pos + 1 < raw.Length)
        {
            if (!TryAdvanceJpegMarker(raw, ref pos, out byte marker))
            {
                break;
            }

            if (marker == 0xD9)
            {
                ms.Write([0xFF, 0xD9]);
                sanitized = ms.ToArray();
                return true;
            }

            if (marker == 0xDA)
            {
                ms.Write([0xFF, 0xDA]);
                ms.Write(raw[pos..]);
                sanitized = ms.ToArray();
                return true;
            }

            if (!TryCopyNonMetadataJpegSegment(raw, ref pos, marker, ms))
            {
                sanitized = [];
                return false;
            }
        }

        sanitized = [];
        return false;
    }

    private static bool TryAdvanceJpegMarker(ReadOnlySpan<byte> raw, ref int pos, out byte marker)
    {
        marker = 0;
        if (raw[pos] != 0xFF)
        {
            return false;
        }

        while (pos < raw.Length && raw[pos] == 0xFF)
        {
            pos++;
        }

        if (pos >= raw.Length)
        {
            return false;
        }

        marker = raw[pos++];
        return true;
    }

    private static bool TryCopyNonMetadataJpegSegment(ReadOnlySpan<byte> raw, ref int pos, byte marker, MemoryStream ms)
    {
        if (pos + 2 > raw.Length)
        {
            return false;
        }

        ushort segLen = BinaryPrimitives.ReadUInt16BigEndian(raw.Slice(pos, 2));
        if (segLen < 2 || pos + segLen > raw.Length)
        {
            return false;
        }

        bool isApp1To15OrComment = (marker is >= 0xE1 and <= 0xEF) || marker == 0xFE;
        if (!isApp1To15OrComment)
        {
            ms.WriteByte(0xFF);
            ms.WriteByte(marker);
            ms.Write(raw.Slice(pos, segLen));
        }

        pos += segLen;
        return true;
    }

    private static VisionPrivacyGateDecision Deny(string code) =>
        new(false, code, ReadOnlyMemory<byte>.Empty, string.Empty);
}
