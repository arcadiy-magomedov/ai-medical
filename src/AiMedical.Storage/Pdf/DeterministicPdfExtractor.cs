using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ports;
using AiMedical.Domain.Primitives;

namespace AiMedical.Storage.Pdf;

/// <summary>
/// Pure-BCL deterministic clinical PDF text and laboratory-table extractor supporting uncompressed and <c>FlateDecode</c>
/// PDF streams, literal <c>(...)</c> and UTF-16BE/UTF-8 hex <c>&lt;...&gt;</c> strings, Czech/Cyrillic typography,
/// comma-decimal lab rows, and Czech birth-number decoding with immediate national-ID redaction.
/// </summary>
public sealed partial class DeterministicPdfExtractor
{
    /// <summary>
    /// Placeholder token substituted whenever a national/birth identifier is scrubbed in memory.
    /// </summary>
    public const string RedactedNationalIdPlaceholder = "[REDACTED_NATIONAL_ID]";

    /// <summary>
    /// Maximum decompressed byte count permitted for a single PDF <c>FlateDecode</c> stream (16 MiB).
    /// </summary>
    public const int MaxDecompressedStreamBytes = 16 * 1024 * 1024;

    private const int MaxTotalDecompressedBytes = 32 * 1024 * 1024;
    private const int FlateReadChunkBytes = 8 * 1024;

    private static ReadOnlySpan<byte> PdfHeaderMagic => "%PDF-"u8;

    private readonly ILoincRxNormCatalog? _catalog;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeterministicPdfExtractor"/> class.
    /// </summary>
    /// <param name="catalog">Optional local LOINC/RxNorm catalog used to map extracted lab labels.</param>
    /// <param name="timeProvider">Optional deterministic clock source used for 2-digit year disambiguation (defaults to <see cref="TimeProvider.System"/>).</param>
    public DeterministicPdfExtractor(
        ILoincRxNormCatalog? catalog = null,
        TimeProvider? timeProvider = null)
    {
        _catalog = catalog;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Extracts redacted header metadata, logical lines, and normalized laboratory rows from an in-memory PDF stream.
    /// </summary>
    /// <param name="pdfStream">Readable stream containing PDF bytes.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The extracted <see cref="ExtractedClinicalPdfDocument"/>.</returns>
    public async Task<ExtractedClinicalPdfDocument> ExtractAsync(Stream pdfStream, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pdfStream);
        byte[] pdfBytes = await ReadBoundedInputStreamAsync(pdfStream, MaxTotalDecompressedBytes, ct).ConfigureAwait(false);
        return await ExtractAsync(pdfBytes, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Extracts redacted header metadata, logical lines, and normalized laboratory rows from an in-memory PDF byte buffer.
    /// </summary>
    /// <param name="pdfBytes">In-memory PDF byte buffer.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The extracted <see cref="ExtractedClinicalPdfDocument"/>.</returns>
    public async Task<ExtractedClinicalPdfDocument> ExtractAsync(ReadOnlyMemory<byte> pdfBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte[] raw = pdfBytes.ToArray();
        if (raw.Length < 8 || !raw.AsSpan(0, 5).SequenceEqual(PdfHeaderMagic))
        {
            throw new InvalidDataException("Input byte buffer does not begin with a valid '%PDF-' header.");
        }

        List<byte[]> decodedStreams = ExtractDecodedStreams(raw);
        Dictionary<int, string> cidUnicodeMap = ExtractToUnicodeMappings(decodedStreams);
        List<string> rawLines = ExtractLogicalLinesFromStreams(decodedStreams, cidUnicodeMap);

        HeaderScanSummary summary = ScanAndRedactHeaderLines(rawLines, _timeProvider.GetUtcNow().Year);
        string redactedFullText = string.Join('\n', summary.RedactedLines);
        string languageTag = DetectDocumentLanguageTag(redactedFullText);
        DateOnly? resolvedDob = summary.ExplicitDob ?? summary.NationalIdDerivedDob;
        bool dobFromNationalId = !summary.ExplicitDob.HasValue && summary.NationalIdDerivedDob.HasValue;

        List<ExtractedPdfLabRow> labRows = await ParseLabRowsAsync(summary.RedactedLines, languageTag, ct).ConfigureAwait(false);

        return new ExtractedClinicalPdfDocument(
            ExtractedHeaderName: summary.HeaderName,
            ExtractedHeaderDateOfBirth: resolvedDob,
            WasBirthDateDerivedFromNationalId: dobFromNationalId,
            NationalIdentifierRedacted: summary.AnyNationalIdRedacted,
            DetectedLanguageTag: languageTag,
            SourceFacilityName: summary.FacilityName,
            SpecimenCollectedAtUtc: summary.SpecimenUtc,
            RedactedLines: summary.RedactedLines,
            RedactedFullText: redactedFullText,
            LabRows: labRows);
    }

    private static HeaderScanSummary ScanAndRedactHeaderLines(List<string> rawLines, int referenceYear)
    {
        string? headerName = null;
        DateOnly? explicitDob = null;
        DateOnly? nationalIdDerivedDob = null;
        bool anyNationalIdRedacted = false;
        string? facilityName = null;
        DateTimeOffset? specimenUtc = null;
        List<string> redactedLines = new(rawLines.Count);

        foreach (string line in rawLines)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            (string scrubbedLine, DateOnly? rcDob, bool scrubbed) = DecodeAndRedactNationalIdentifiers(trimmed, referenceYear);
            anyNationalIdRedacted |= scrubbed;
            nationalIdDerivedDob ??= rcDob;
            headerName ??= TryMatchHeaderField(scrubbedLine, HeaderNameRegex());
            facilityName ??= TryMatchHeaderField(scrubbedLine, HeaderFacilityRegex());

            if (!explicitDob.HasValue && TryMatchHeaderField(scrubbedLine, HeaderDobRegex()) is string dobText
                && TryParseFlexibleDate(dobText, out DateOnly parsedDob))
            {
                explicitDob = parsedDob;
            }

            if (!specimenUtc.HasValue && TryMatchHeaderField(scrubbedLine, HeaderSpecimenDateRegex()) is string specText
                && TryParseSpecimenTimestamp(specText, out DateTimeOffset parsedSpec))
            {
                specimenUtc = parsedSpec;
            }

            redactedLines.Add(scrubbedLine);
        }

        return new HeaderScanSummary(
            headerName,
            explicitDob,
            nationalIdDerivedDob,
            anyNationalIdRedacted,
            facilityName,
            specimenUtc,
            redactedLines);
    }

    /// <summary>
    /// Decodes a Czech/Slovak birth number (<c>YYMMDD/XXXX</c> or <c>YYMMDD/XXX</c>, including <c>+50</c> female and post-2004 <c>+20</c>/<c>+70</c> month codes)
    /// into a calendar <see cref="DateOnly"/> in memory without persisting the identifier.
    /// </summary>
    /// <param name="birthNumberText">Candidate birth number text (for example, synthetic <c>850412/0000</c>).</param>
    /// <param name="referenceYear">Current calendar year for 2-digit century resolution.</param>
    /// <param name="birthDate">Decoded <see cref="DateOnly"/> when valid.</param>
    /// <returns><see langword="true"/> if a valid birth date was decoded; otherwise, <see langword="false"/>.</returns>
    public static bool TryDecodeCzechBirthNumberDate(
        string birthNumberText,
        int referenceYear,
        out DateOnly birthDate)
    {
        birthDate = default;
        if (!TryExtractBirthNumberDigits(birthNumberText, out string digits, out bool isSyntheticZeroSerial))
        {
            return false;
        }

        if (digits.Length == 10 && !isSyntheticZeroSerial && !IsValidBirthNumberMod11(digits))
        {
            return false;
        }

        int yy = int.Parse(digits.AsSpan(0, 2), CultureInfo.InvariantCulture);
        int rawMonth = int.Parse(digits.AsSpan(2, 2), CultureInfo.InvariantCulture);
        int day = int.Parse(digits.AsSpan(4, 2), CultureInfo.InvariantCulture);
        int month = NormalizeCzechBirthNumberMonth(rawMonth);
        if (month == 0)
        {
            return false;
        }

        int year = ResolveCzechBirthNumberYear(yy, digits.Length, referenceYear);
        if (day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        birthDate = new DateOnly(year, month, day);
        return true;
    }

    private static bool TryExtractBirthNumberDigits(
        string birthNumberText,
        out string digits,
        out bool isSyntheticZeroSerial)
    {
        digits = string.Empty;
        isSyntheticZeroSerial = false;
        if (string.IsNullOrWhiteSpace(birthNumberText))
        {
            return false;
        }

        int slashIdx = birthNumberText.IndexOf('/', StringComparison.Ordinal);
        if (slashIdx > 0)
        {
            string serial = birthNumberText[(slashIdx + 1)..].Trim();
            isSyntheticZeroSerial = string.Equals(serial, "0000", StringComparison.Ordinal);
        }

        StringBuilder sb = new(12);
        foreach (char c in birthNumberText)
        {
            if (char.IsAsciiDigit(c))
            {
                sb.Append(c);
            }
            else if (c is not ('/' or ' '))
            {
                return false;
            }
        }

        if (sb.Length is not (9 or 10))
        {
            return false;
        }

        digits = sb.ToString();
        return true;
    }

    private static bool IsValidBirthNumberMod11(string tenDigits)
    {
        long numeric = long.Parse(tenDigits, CultureInfo.InvariantCulture);
        long firstNineMod11 = long.Parse(tenDigits[..9], CultureInfo.InvariantCulture) % 11;
        int checkDigit = tenDigits[9] - '0';
        return (numeric % 11 == 0) || (firstNineMod11 == 10 && checkDigit == 0);
    }

    private static int NormalizeCzechBirthNumberMonth(int rawMonth) => rawMonth switch
    {
        >= 71 and <= 82 => rawMonth - 70,
        >= 51 and <= 62 => rawMonth - 50,
        >= 21 and <= 32 => rawMonth - 20,
        >= 1 and <= 12 => rawMonth,
        _ => 0,
    };

    private static int ResolveCzechBirthNumberYear(int yy, int digitCount, int referenceYear)
    {
        if (digitCount == 9)
        {
            return yy < 54 ? 1900 + yy : 1800 + yy;
        }

        int candidate2000 = 2000 + yy;
        return yy <= 53 && candidate2000 <= referenceYear ? candidate2000 : 1900 + yy;
    }

    private static List<byte[]> ExtractDecodedStreams(byte[] pdfBytes)
    {
        List<byte[]> streams = [];
        string latinView = Encoding.Latin1.GetString(pdfBytes);
        int searchPos = 0;
        long totalDecodedBytes = 0;

        while (searchPos < latinView.Length)
        {
            int streamToken = FindStreamKeyword(latinView, searchPos);
            if (streamToken < 0)
            {
                break;
            }

            int dictStart = latinView.LastIndexOf("<<", streamToken, StringComparison.Ordinal);
            string dictSlice = dictStart >= 0
                ? latinView[dictStart..streamToken]
                : string.Empty;

            int dataStart = streamToken + 6;
            if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == (byte)'\r')
            {
                dataStart++;
            }

            if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == (byte)'\n')
            {
                dataStart++;
            }

            int endStreamPos = latinView.IndexOf("endstream", dataStart, StringComparison.Ordinal);
            if (endStreamPos < 0)
            {
                break;
            }

            int dataEnd = endStreamPos;
            while (dataEnd > dataStart && (pdfBytes[dataEnd - 1] == (byte)'\n' || pdfBytes[dataEnd - 1] == (byte)'\r' || pdfBytes[dataEnd - 1] == (byte)' '))
            {
                dataEnd--;
            }

            int rawLen = Math.Max(0, dataEnd - dataStart);
            if (rawLen > 0)
            {
                AppendDecodedPdfStream(pdfBytes.AsSpan(dataStart, rawLen), dictSlice, streams, ref totalDecodedBytes);
            }

            searchPos = endStreamPos + 9;
        }

        return streams;
    }

    private static void AppendDecodedPdfStream(
        ReadOnlySpan<byte> rawSlice,
        string dictSlice,
        List<byte[]> streams,
        ref long totalDecodedBytes)
    {
        bool isFlate = dictSlice.Contains("/FlateDecode", StringComparison.Ordinal);
        if (!isFlate && rawSlice.Length > MaxDecompressedStreamBytes)
        {
            throw new InvalidDataException(
                $"Uncompressed PDF stream exceeded maximum permitted size of {MaxDecompressedStreamBytes} bytes.");
        }

        byte[]? decoded = isFlate ? TryDecompressFlate(rawSlice) : rawSlice.ToArray();
        if (decoded is null || decoded.Length == 0)
        {
            return;
        }

        totalDecodedBytes += decoded.Length;
        if (totalDecodedBytes > MaxTotalDecompressedBytes)
        {
            throw new InvalidDataException(
                $"Cumulative decompressed PDF stream bytes exceeded maximum permitted size of {MaxTotalDecompressedBytes} bytes.");
        }

        streams.Add(decoded);
    }

    private static int FindStreamKeyword(string latinView, int startIndex)
    {
        int pos = startIndex;
        while (pos < latinView.Length)
        {
            int idx = latinView.IndexOf("stream", pos, StringComparison.Ordinal);
            if (idx < 0)
            {
                return -1;
            }

            bool precededByEnd = idx >= 3 && string.Equals(latinView.Substring(idx - 3, 3), "end", StringComparison.Ordinal);
            int afterIdx = idx + 6;
            bool validAfter = afterIdx < latinView.Length && (latinView[afterIdx] == '\r' || latinView[afterIdx] == '\n');

            if (!precededByEnd && validAfter)
            {
                return idx;
            }

            pos = idx + 6;
        }

        return -1;
    }

    private static byte[]? TryDecompressFlate(ReadOnlySpan<byte> compressed)
    {
        byte[] compressedBytes = compressed.ToArray();
        if (TryDecompressBoundedStream(compressedBytes, useZLibHeader: true, out byte[]? zlibDecoded))
        {
            return zlibDecoded;
        }

        return TryDecompressBoundedStream(compressedBytes, useZLibHeader: false, out byte[]? deflateDecoded)
            ? deflateDecoded
            : null;
    }

    private static bool TryDecompressBoundedStream(
        byte[] compressedBytes,
        bool useZLibHeader,
        out byte[]? decoded)
    {
        decoded = null;
        bool capExceeded = false;
        try
        {
            using MemoryStream input = new(compressedBytes, writable: false);
            using Stream decompressor = useZLibHeader
                ? new ZLibStream(input, CompressionMode.Decompress)
                : new DeflateStream(input, CompressionMode.Decompress);
            decoded = ReadBoundedDecompressedBytes(decompressor, MaxDecompressedStreamBytes, out capExceeded);
            return true;
        }
        catch (InvalidDataException) when (!capExceeded)
        {
            return false;
        }
    }

    private static byte[] ReadBoundedDecompressedBytes(Stream source, int maxBytes, out bool capExceeded)
    {
        capExceeded = false;
        using MemoryStream output = new();
        byte[] chunk = new byte[FlateReadChunkBytes];
        long totalRead = 0;

        while (true)
        {
            int bytesRead = source.Read(chunk, 0, chunk.Length);
            if (bytesRead == 0)
            {
                return output.ToArray();
            }

            totalRead += bytesRead;
            if (totalRead > maxBytes)
            {
                capExceeded = true;
                throw new InvalidDataException(
                    $"Decompressed PDF FlateDecode stream exceeded maximum permitted size of {maxBytes} bytes.");
            }

            output.Write(chunk, 0, bytesRead);
        }
    }

    private static async Task<byte[]> ReadBoundedInputStreamAsync(Stream source, int maxBytes, CancellationToken ct)
    {
        using MemoryStream output = new();
        byte[] chunk = new byte[FlateReadChunkBytes];
        long totalRead = 0;

        while (true)
        {
            int bytesRead = await source.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                return output.ToArray();
            }

            totalRead += bytesRead;
            if (totalRead > maxBytes)
            {
                throw new InvalidDataException(
                    $"Input PDF stream exceeded maximum permitted size of {maxBytes} bytes.");
            }

            await output.WriteAsync(chunk.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
        }
    }

    private static Dictionary<int, string> ExtractToUnicodeMappings(List<byte[]> streams)
    {
        Dictionary<int, string> map = [];
        foreach (byte[] stream in streams)
        {
            string text = Encoding.Latin1.GetString(stream);
            if (!text.Contains("beginbfchar", StringComparison.Ordinal) && !text.Contains("beginbfrange", StringComparison.Ordinal))
            {
                continue;
            }

            PopulateBfCharMappings(text, map);
            PopulateBfRangeMappings(text, map);
        }

        return map;
    }

    private static void PopulateBfCharMappings(string text, Dictionary<int, string> map)
    {
        MatchCollection matches = BfCharEntryRegex().Matches(text);
        for (int i = 0; i < matches.Count; i++)
        {
            GroupCollection groups = matches[i].Groups;
            if (int.TryParse(groups["src"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
            {
                string target = DecodeHexUtf16Be(groups["dst"].Value);
                if (target.Length > 0)
                {
                    map[code] = target;
                }
            }
        }
    }

    private static void PopulateBfRangeMappings(string text, Dictionary<int, string> map)
    {
        MatchCollection matches = BfRangeEntryRegex().Matches(text);
        for (int i = 0; i < matches.Count; i++)
        {
            GroupCollection groups = matches[i].Groups;
            if (int.TryParse(groups["start"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int startCode)
                && int.TryParse(groups["end"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int endCode)
                && int.TryParse(groups["base"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int targetBase)
                && endCode >= startCode
                && (endCode - startCode) <= 512)
            {
                for (int code = startCode; code <= endCode; code++)
                {
                    int mappedCodePoint = targetBase + (code - startCode);
                    if (mappedCodePoint is > 0 and <= 0x10FFFF)
                    {
                        map[code] = char.ConvertFromUtf32(mappedCodePoint);
                    }
                }
            }
        }
    }

    private static List<string> ExtractLogicalLinesFromStreams(
        List<byte[]> streams,
        Dictionary<int, string> cidUnicodeMap)
    {
        List<string> lines = [];
        StringBuilder currentLine = new();

        foreach (byte[] stream in streams)
        {
            string content = Encoding.Latin1.GetString(stream);
            if (content.Contains("beginbfchar", StringComparison.Ordinal) || content.Contains("beginbfrange", StringComparison.Ordinal))
            {
                continue;
            }

            ParseContentStreamOperators(stream, cidUnicodeMap, lines, currentLine);
            FlushLine(lines, currentLine);
        }

        return lines;
    }

    private static void ParseContentStreamOperators(
        byte[] content,
        Dictionary<int, string> cidMap,
        List<string> lines,
        StringBuilder currentLine)
    {
        List<PdfToken> operandStack = [];
        double? lastTmY = null;
        int index = 0;

        while (index < content.Length)
        {
            SkipPdfWhitespaceAndComments(content, ref index);
            if (index >= content.Length)
            {
                break;
            }

            if (TryConsumeDelimiterToken(content, ref index, cidMap, operandStack))
            {
                continue;
            }

            string word = ReadWord(content, ref index);
            if (word.Length == 0)
            {
                index++;
                continue;
            }

            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
            {
                operandStack.Add(new PdfToken(PdfTokenKind.Number, word, num));
                continue;
            }

            HandlePdfOperator(word, operandStack, ref lastTmY, lines, currentLine);
            operandStack.Clear();
        }
    }

    private static bool TryConsumeDelimiterToken(
        byte[] content,
        ref int index,
        Dictionary<int, string> cidMap,
        List<PdfToken> operandStack)
    {
        byte b = content[index];
        if (b == (byte)'(')
        {
            byte[] literalBytes = ReadLiteralStringBytes(content, ref index);
            operandStack.Add(new PdfToken(PdfTokenKind.LiteralString, DecodePdfLiteralBytes(literalBytes), 0));
            return true;
        }

        if (b == (byte)'<' && (index + 1 >= content.Length || content[index + 1] != (byte)'<'))
        {
            string hexContent = ReadHexStringContent(content, ref index);
            operandStack.Add(new PdfToken(PdfTokenKind.HexString, DecodePdfHexString(hexContent, cidMap), 0));
            return true;
        }

        if ((b == (byte)'<' || b == (byte)'>') && index + 1 < content.Length && content[index + 1] == b)
        {
            index += 2;
            return true;
        }

        if (b == (byte)'[')
        {
            operandStack.Add(new PdfToken(PdfTokenKind.TextArray, ReadArrayText(content, ref index, cidMap), 0));
            return true;
        }

        if (b == (byte)'/')
        {
            _ = ReadWord(content, ref index);
            operandStack.Add(new PdfToken(PdfTokenKind.Name, string.Empty, 0));
            return true;
        }

        return false;
    }

    private static void HandlePdfOperator(
        string op,
        List<PdfToken> operands,
        ref double? lastTmY,
        List<string> lines,
        StringBuilder currentLine)
    {
        switch (op)
        {
            case "BT":
            case "ET":
                FlushLine(lines, currentLine);
                lastTmY = null;
                break;

            case "T*":
                FlushLine(lines, currentLine);
                break;

            case "Td":
            case "TD":
                HandleTdMove(operands, lines, currentLine);
                break;

            case "Tm":
                HandleTmMatrix(operands, ref lastTmY, lines, currentLine);
                break;

            case "Tj":
            case "TJ":
                if (operands.Count >= 1)
                {
                    AppendFragment(currentLine, operands[^1].TextValue, lines);
                }

                break;

            case "'":
            case "\"":
                FlushLine(lines, currentLine);
                if (operands.Count >= 1)
                {
                    AppendFragment(currentLine, operands[^1].TextValue, lines);
                }

                break;
        }
    }

    private static void HandleTdMove(List<PdfToken> operands, List<string> lines, StringBuilder currentLine)
    {
        if (operands.Count < 2 || operands[^1].Kind != PdfTokenKind.Number)
        {
            return;
        }

        if (Math.Abs(operands[^1].NumericValue) > 0.5)
        {
            FlushLine(lines, currentLine);
        }
        else if (operands[^2].Kind == PdfTokenKind.Number && operands[^2].NumericValue > 4.0 && currentLine.Length > 0 && currentLine[^1] != ' ')
        {
            currentLine.Append(' ');
        }
    }

    private static void HandleTmMatrix(
        List<PdfToken> operands,
        ref double? lastTmY,
        List<string> lines,
        StringBuilder currentLine)
    {
        if (operands.Count < 6 || operands[^1].Kind != PdfTokenKind.Number)
        {
            return;
        }

        double y = operands[^1].NumericValue;
        if (lastTmY.HasValue && Math.Abs(y - lastTmY.Value) > 1.5)
        {
            FlushLine(lines, currentLine);
        }
        else if (lastTmY.HasValue && currentLine.Length > 0 && currentLine[^1] != ' ')
        {
            currentLine.Append(' ');
        }

        lastTmY = y;
    }

    private static void AppendFragment(StringBuilder currentLine, string text, List<string> lines)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] parts = normalized.Split('\n');
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                FlushLine(lines, currentLine);
            }

            currentLine.Append(parts[i]);
        }
    }

    private static void FlushLine(List<string> lines, StringBuilder currentLine)
    {
        if (currentLine.Length == 0)
        {
            return;
        }

        string collapsed = CollapseHorizontalSpaces(currentLine.ToString());
        currentLine.Clear();
        if (collapsed.Length > 0)
        {
            lines.Add(collapsed);
        }
    }

    private static string CollapseHorizontalSpaces(string input)
    {
        StringBuilder sb = new(input.Length);
        bool prevSpace = true;
        foreach (char c in input)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else if (!char.IsControl(c))
            {
                sb.Append(c);
                prevSpace = false;
            }
        }

        return sb.ToString().Trim();
    }

    private static void SkipPdfWhitespaceAndComments(byte[] content, ref int index)
    {
        while (index < content.Length)
        {
            byte b = content[index];
            if (b is 0 or 9 or 10 or 12 or 13 or 32)
            {
                index++;
            }
            else if (b == (byte)'%')
            {
                while (index < content.Length && content[index] is not ((byte)'\n' or (byte)'\r'))
                {
                    index++;
                }
            }
            else
            {
                break;
            }
        }
    }

    private static byte[] ReadLiteralStringBytes(byte[] content, ref int index)
    {
        index++; // skip '('
        int depth = 1;
        using MemoryStream ms = new();

        while (index < content.Length && depth > 0)
        {
            byte b = content[index++];
            if (b == (byte)'\\')
            {
                ConsumeLiteralEscapeSequence(content, ref index, ms);
            }
            else if (b == (byte)'(')
            {
                depth++;
                ms.WriteByte(b);
            }
            else if (b == (byte)')')
            {
                depth--;
                if (depth > 0)
                {
                    ms.WriteByte(b);
                }
            }
            else
            {
                ms.WriteByte(b);
            }
        }

        return ms.ToArray();
    }

    private static void ConsumeLiteralEscapeSequence(byte[] content, ref int index, MemoryStream ms)
    {
        if (index >= content.Length)
        {
            return;
        }

        byte esc = content[index++];
        switch (esc)
        {
            case (byte)'n':
                ms.WriteByte((byte)'\n');
                break;
            case (byte)'r':
                ms.WriteByte((byte)'\r');
                break;
            case (byte)'t':
                ms.WriteByte((byte)'\t');
                break;
            case (byte)'b':
                ms.WriteByte((byte)'\b');
                break;
            case (byte)'f':
                ms.WriteByte((byte)'\f');
                break;
            case (byte)'(':
            case (byte)')':
            case (byte)'\\':
                ms.WriteByte(esc);
                break;
            case (byte)'\r':
                if (index < content.Length && content[index] == (byte)'\n')
                {
                    index++;
                }

                break;
            case (byte)'\n':
                break;
            default:
                if (esc is >= (byte)'0' and <= (byte)'7')
                {
                    int octal = esc - '0';
                    for (int k = 0; k < 2 && index < content.Length && content[index] is >= (byte)'0' and <= (byte)'7'; k++)
                    {
                        octal = (octal * 8) + (content[index++] - '0');
                    }

                    ms.WriteByte((byte)(octal & 0xFF));
                }
                else
                {
                    ms.WriteByte(esc);
                }

                break;
        }
    }

    private static string ReadHexStringContent(byte[] content, ref int index)
    {
        index++; // skip '<'
        StringBuilder sb = new();
        while (index < content.Length)
        {
            byte b = content[index++];
            if (b == (byte)'>')
            {
                break;
            }

            char c = (char)b;
            if (char.IsAsciiHexDigit(c))
            {
                sb.Append(c);
            }
        }

        if (sb.Length % 2 != 0)
        {
            sb.Append('0');
        }

        return sb.ToString();
    }

    private static string ReadArrayText(byte[] content, ref int index, Dictionary<int, string> cidMap)
    {
        index++; // skip '['
        StringBuilder sb = new();
        while (index < content.Length)
        {
            SkipPdfWhitespaceAndComments(content, ref index);
            if (index >= content.Length)
            {
                break;
            }

            byte b = content[index];
            if (b == (byte)']')
            {
                index++;
                break;
            }

            if (b == (byte)'(')
            {
                byte[] lit = ReadLiteralStringBytes(content, ref index);
                sb.Append(DecodePdfLiteralBytes(lit));
            }
            else if (b == (byte)'<')
            {
                string hex = ReadHexStringContent(content, ref index);
                sb.Append(DecodePdfHexString(hex, cidMap));
            }
            else
            {
                string word = ReadWord(content, ref index);
                if (word.Length == 0)
                {
                    index++;
                    continue;
                }

                if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double kerning)
                    && kerning <= -180.0
                    && sb.Length > 0
                    && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }
            }
        }

        return sb.ToString();
    }

    private static string ReadWord(byte[] content, ref int index)
    {
        int start = index;
        if (index < content.Length && content[index] == (byte)'/')
        {
            index++;
        }

        while (index < content.Length)
        {
            byte b = content[index];
            if (b is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'/' or (byte)'%')
            {
                break;
            }

            index++;
        }

        return Encoding.Latin1.GetString(content, start, index - start);
    }

    private static string DecodePdfLiteralBytes(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        UTF8Encoding strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static string DecodePdfHexString(string hex, Dictionary<int, string> cidMap)
    {
        if (hex.Length == 0)
        {
            return string.Empty;
        }

        byte[] bytes = Convert.FromHexString(hex);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (cidMap.Count > 0 && bytes.Length % 2 == 0)
        {
            StringBuilder mapped = new();
            bool allMapped = true;
            for (int i = 0; i < bytes.Length; i += 2)
            {
                int cid = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i, 2));
                if (cidMap.TryGetValue(cid, out string? uni))
                {
                    mapped.Append(uni);
                }
                else
                {
                    allMapped = false;
                    break;
                }
            }

            if (allMapped)
            {
                return mapped.ToString();
            }
        }

        if (bytes.Length % 2 == 0 && LooksLikeUtf16BigEndian(bytes))
        {
            return Encoding.BigEndianUnicode.GetString(bytes);
        }

        return DecodePdfLiteralBytes(bytes);
    }

    private static bool LooksLikeUtf16BigEndian(byte[] bytes)
    {
        int zeroOrScriptHighBytes = 0;
        int pairs = bytes.Length / 2;
        for (int i = 0; i < bytes.Length; i += 2)
        {
            byte hi = bytes[i];
            if (hi is 0x00 or 0x01 or 0x04 or 0x20)
            {
                zeroOrScriptHighBytes++;
            }
        }

        return pairs > 0 && zeroOrScriptHighBytes == pairs && bytes.Any(static b => b == 0x00 || b == 0x04);
    }

    private static string DecodeHexUtf16Be(string hex)
    {
        byte[] bytes = Convert.FromHexString(hex.Length % 2 == 0 ? hex : "0" + hex);
        return bytes.Length % 2 == 0
            ? Encoding.BigEndianUnicode.GetString(bytes)
            : Encoding.Latin1.GetString(bytes);
    }

    private static (string ScrubbedLine, DateOnly? DerivedBirthDate, bool WasRedacted) DecodeAndRedactNationalIdentifiers(
        string line,
        int referenceYear)
    {
        DateOnly? firstDecodedDob = null;
        bool redacted = false;

        string scrubbed = SlashedBirthNumberRegex().Replace(line, match =>
        {
            if (TryDecodeCzechBirthNumberDate(match.Value, referenceYear, out DateOnly dob) && !firstDecodedDob.HasValue)
            {
                firstDecodedDob = dob;
            }

            redacted = true;
            return RedactedNationalIdPlaceholder;
        });

        scrubbed = LabeledSlashlessNationalIdRegex().Replace(scrubbed, match =>
        {
            string labelPrefix = match.Groups["prefix"].Value;
            string rawDigits = match.Groups["digits"].Value;
            if (TryDecodeCzechBirthNumberDate(rawDigits, referenceYear, out DateOnly dob) && !firstDecodedDob.HasValue)
            {
                firstDecodedDob = dob;
            }

            redacted = true;
            return $"{labelPrefix}{RedactedNationalIdPlaceholder}";
        });

        return (scrubbed, firstDecodedDob, redacted);
    }

    private static string? TryMatchHeaderField(string line, Regex pattern)
    {
        Match match = pattern.Match(line);
        if (!match.Success)
        {
            return null;
        }

        string value = match.Groups["val"].Value.Trim();
        if (value.Contains(RedactedNationalIdPlaceholder, StringComparison.Ordinal))
        {
            value = value.Replace(RedactedNationalIdPlaceholder, string.Empty, StringComparison.Ordinal).Trim(' ', ',', ';', '|', '-');
        }

        return value.Length > 0 ? value : null;
    }

    private static bool TryParseFlexibleDate(string rawDateText, out DateOnly result)
    {
        string token = rawDateText.Trim();
        int spaceIdx = token.IndexOf(' ', StringComparison.Ordinal);
        if (spaceIdx > 0)
        {
            token = token[..spaceIdx].Trim(',', ';');
        }

        string[] exactFormats =
        [
            "yyyy-MM-dd",
            "dd.MM.yyyy",
            "d.M.yyyy",
            "dd.M.yyyy",
            "d.MM.yyyy",
            "MM/dd/yyyy",
            "M/d/yyyy",
            "dd/MM/yyyy",
        ];

        return DateOnly.TryParseExact(token, exactFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static bool TryParseSpecimenTimestamp(string rawText, out DateTimeOffset timestampUtc)
    {
        string cleaned = rawText.Trim();
        string[] dateTimeFormats =
        [
            "yyyy-MM-dd HH:mm",
            "yyyy-MM-dd'T'HH:mm:ss'Z'",
            "yyyy-MM-dd'T'HH:mm:sszzz",
            "dd.MM.yyyy HH:mm",
            "d.M.yyyy H:mm",
            "dd.MM.yyyy H:mm",
        ];

        if (DateTimeOffset.TryParseExact(
            cleaned,
            dateTimeFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out timestampUtc))
        {
            return true;
        }

        if (TryParseFlexibleDate(cleaned, out DateOnly dateOnly))
        {
            timestampUtc = new DateTimeOffset(dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), TimeSpan.Zero);
            return true;
        }

        timestampUtc = default;
        return false;
    }

    private static string DetectDocumentLanguageTag(string text)
    {
        int cyrillicCount = 0;
        int czechDiacriticCount = 0;

        foreach (char c in text)
        {
            if (c is >= '\u0400' and <= '\u04FF')
            {
                cyrillicCount++;
            }
            else if ("áčďéěíňóřšťúůýžÁČĎÉĚÍŇÓŘŠŤÚŮÝŽ".Contains(c, StringComparison.Ordinal))
            {
                czechDiacriticCount++;
            }
        }

        if (cyrillicCount >= 3)
        {
            return "ru-RU";
        }

        if (czechDiacriticCount >= 1
            || text.Contains("Pacient:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Datum narozen", StringComparison.OrdinalIgnoreCase)
            || text.Contains("mmol/l", StringComparison.Ordinal))
        {
            return "cs-CZ";
        }

        return "en-US";
    }

    private async Task<List<ExtractedPdfLabRow>> ParseLabRowsAsync(
        List<string> redactedLines,
        string languageTag,
        CancellationToken ct)
    {
        List<ExtractedPdfLabRow> parsedRows = [];
        foreach (string line in redactedLines)
        {
            ExtractedPdfLabRow? row = await TryParseSingleLabRowAsync(line, languageTag, ct).ConfigureAwait(false);
            if (row is not null)
            {
                parsedRows.Add(row);
            }
        }

        return parsedRows;
    }

    private async Task<ExtractedPdfLabRow?> TryParseSingleLabRowAsync(
        string line,
        string languageTag,
        CancellationToken ct)
    {
        if (IsHeaderMetadataLine(line))
        {
            return null;
        }

        Match rowMatch = LabRowPatternRegex().Match(line);
        if (!rowMatch.Success)
        {
            return null;
        }

        string rawLabel = rowMatch.Groups["name"].Value.Trim(' ', ':', '|', '\t', '-');
        if (rawLabel.Length < 2 || rawLabel.All(static c => !char.IsLetter(c))
            || !TryParseLocalizedDecimal(rowMatch.Groups["val"].Value, out decimal rawValue))
        {
            return null;
        }

        string comparator = string.IsNullOrWhiteSpace(rowMatch.Groups["comp"].Value) ? "=" : rowMatch.Groups["comp"].Value.Trim();
        string rawUnit = rowMatch.Groups["unit"].Value.Trim();
        string? rawRangeText = rowMatch.Groups["range"].Success && !string.IsNullOrWhiteSpace(rowMatch.Groups["range"].Value)
            ? rowMatch.Groups["range"].Value.Trim()
            : null;
        LabAbnormalityClassification? printedFlag = ParsePrintedFlag(rowMatch.Groups["flag"].Value);
        (decimal? refLowRaw, decimal? refHighRaw) = ParseReferenceInterval(rawRangeText);

        AnalyteCatalogMatch? match = _catalog is not null
            ? await _catalog.LookupAnalyteAsync(rawLabel, specimenMatrixHint: null, languageTagHint: languageTag, ct).ConfigureAwait(false)
            : null;

        (UcumUnit? canonicalUnit, decimal conversionFactor) = ResolveCanonicalUnitAndFactor(rawUnit, match);
        decimal canonicalValue = Math.Round(rawValue * conversionFactor, 4, MidpointRounding.AwayFromZero);
        decimal? refLowCanonical = refLowRaw.HasValue ? Math.Round(refLowRaw.Value * conversionFactor, 4, MidpointRounding.AwayFromZero) : null;
        decimal? refHighCanonical = refHighRaw.HasValue ? Math.Round(refHighRaw.Value * conversionFactor, 4, MidpointRounding.AwayFromZero) : null;

        return new ExtractedPdfLabRow(
            RawAnalyteLabel: rawLabel,
            ValueComparator: comparator,
            NumericValueRaw: rawValue,
            RawUnit: rawUnit,
            NumericValueCanonical: canonicalValue,
            CanonicalUnit: canonicalUnit,
            QualitativeValue: null,
            ReferenceRangeLowRaw: refLowRaw,
            ReferenceRangeHighRaw: refHighRaw,
            ReferenceRangeLowCanonical: refLowCanonical,
            ReferenceRangeHighCanonical: refHighCanonical,
            ReferenceRangeRawText: rawRangeText,
            PrintedAbnormalFlag: printedFlag,
            CatalogMatch: match);
    }

    private static bool IsHeaderMetadataLine(string line) =>
        HeaderNameRegex().IsMatch(line)
        || HeaderDobRegex().IsMatch(line)
        || HeaderSpecimenDateRegex().IsMatch(line)
        || HeaderFacilityRegex().IsMatch(line)
        || line.Contains(RedactedNationalIdPlaceholder, StringComparison.Ordinal);

    private static bool TryParseLocalizedDecimal(string token, out decimal value)
    {
        string normalized = token.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static (decimal? Low, decimal? High) ParseReferenceInterval(string? rawRangeText)
    {
        if (string.IsNullOrWhiteSpace(rawRangeText))
        {
            return (null, null);
        }

        string cleaned = rawRangeText.Trim('(', ')', '[', ']', ' ');
        Match spanMatch = ReferenceSpanRegex().Match(cleaned);
        if (spanMatch.Success
            && TryParseLocalizedDecimal(spanMatch.Groups["low"].Value, out decimal low)
            && TryParseLocalizedDecimal(spanMatch.Groups["high"].Value, out decimal high)
            && low <= high)
        {
            return (low, high);
        }

        Match upperOnlyMatch = ReferenceUpperOnlyRegex().Match(cleaned);
        if (upperOnlyMatch.Success && TryParseLocalizedDecimal(upperOnlyMatch.Groups["bound"].Value, out decimal upper))
        {
            return (null, upper);
        }

        Match lowerOnlyMatch = ReferenceLowerOnlyRegex().Match(cleaned);
        if (lowerOnlyMatch.Success && TryParseLocalizedDecimal(lowerOnlyMatch.Groups["bound"].Value, out decimal lower))
        {
            return (lower, null);
        }

        return (null, null);
    }

    private static LabAbnormalityClassification? ParsePrintedFlag(string? rawFlag)
    {
        if (string.IsNullOrWhiteSpace(rawFlag))
        {
            return null;
        }

        return rawFlag.Trim().ToUpperInvariant() switch
        {
            "HH" or "++" => LabAbnormalityClassification.CriticalPanicHigh,
            "LL" or "--" => LabAbnormalityClassification.CriticalPanicLow,
            "H" or "+" or "↑" or "HIGH" => LabAbnormalityClassification.High,
            "L" or "-" or "↓" or "LOW" => LabAbnormalityClassification.Low,
            "N" => LabAbnormalityClassification.Normal,
            "A" or "*" => LabAbnormalityClassification.AbnormalQualitative,
            _ => null,
        };
    }

    private static (UcumUnit? Unit, decimal Multiplier) ResolveCanonicalUnitAndFactor(
        string rawUnit,
        AnalyteCatalogMatch? catalogMatch)
    {
        string trimmed = rawUnit.Trim();
        string normalizedUpper = trimmed
            .Replace('μ', 'u')
            .Replace('µ', 'u')
            .ToUpperInvariant();

        if (normalizedUpper is "UKAT/L" or "UKAT/1" && catalogMatch is not null
            && string.Equals(catalogMatch.CanonicalUcumUnit.Value, "U/L", StringComparison.Ordinal))
        {
            return (catalogMatch.CanonicalUcumUnit, 60.0m);
        }

        string? mappedUcum = MapRawUpperUnitToUcum(normalizedUpper);
        if (mappedUcum is not null)
        {
            if (catalogMatch is not null
                && string.Equals(mappedUcum, "g/dL", StringComparison.Ordinal)
                && string.Equals(catalogMatch.CanonicalUcumUnit.Value, "g/L", StringComparison.Ordinal))
            {
                return (catalogMatch.CanonicalUcumUnit, 10.0m);
            }

            return (new UcumUnit(mappedUcum), 1.0m);
        }

        return UcumUnit.TryParse(trimmed, out UcumUnit? fallback)
            ? (fallback, 1.0m)
            : (catalogMatch?.CanonicalUcumUnit, 1.0m);
    }

    private static string? MapRawUpperUnitToUcum(string normalizedUpper) => normalizedUpper switch
    {
        "MMOL/L" or "ММОЛЬ/Л" => "mmol/L",
        "UMOL/L" or "МКМОЛЬ/Л" => "umol/L",
        "NMOL/L" or "НМОЛЬ/Л" => "nmol/L",
        "PMOL/L" or "ПМОЛЬ/Л" => "pmol/L",
        "MMOL/MOL" or "ММОЛЬ/МОЛЬ" => "mmol/mol",
        "MG/L" or "МГ/Л" => "mg/L",
        "G/L" or "Г/Л" => "g/L",
        "G/DL" or "Г/ДЛ" => "g/dL",
        "MG/DL" or "МГ/ДЛ" => "mg/dL",
        "UG/L" or "МКГ/Л" or "NG/ML" or "НГ/МЛ" => "ug/L",
        "NG/L" or "НГ/Л" => "ng/L",
        "UG/G" or "МКГ/Г" => "ug/g",
        "MG/MMOL" or "МГ/ММОЛЬ" => "mg/mmol",
        "U/L" or "ЕД/Л" => "U/L",
        "U/ML" or "ЕД/МЛ" => "U/mL",
        "UKAT/L" or "МККАТ/Л" => "ukat/L",
        "MIU/L" or "MU/L" or "ММЕ/Л" or "МКМЕ/МЛ" => "mIU/L",
        "UIU/ML" => "uIU/mL",
        "10*9/L" or "10^9/L" or "X10^9/L" or "10E9/L" or "10^9/Л" => "10*9/L",
        "10*12/L" or "10^12/L" or "X10^12/L" or "10E12/L" or "10^12/Л" => "10*12/L",
        "FL" or "ФЛ" => "fL",
        "%" => "%",
        "ML/MIN/1.73M2" or "ML/MIN/1,73M2" or "ML/MIN/{1.73_M2}" or "МЛ/МИН/1.73М2" or "МЛ/МИН/1,73М2" => "mL/min/{1.73_m2}",
        _ => null,
    };

    private enum PdfTokenKind
    {
        LiteralString,
        HexString,
        TextArray,
        Name,
        Number,
    }

    private sealed record HeaderScanSummary(
        string? HeaderName,
        DateOnly? ExplicitDob,
        DateOnly? NationalIdDerivedDob,
        bool AnyNationalIdRedacted,
        string? FacilityName,
        DateTimeOffset? SpecimenUtc,
        List<string> RedactedLines);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PdfToken(PdfTokenKind Kind, string TextValue, double NumericValue);

    [GeneratedRegex(@"<(?<src>[0-9A-Fa-f]+)>\s*<(?<dst>[0-9A-Fa-f]+)>", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BfCharEntryRegex();

    [GeneratedRegex(@"<(?<start>[0-9A-Fa-f]+)>\s*<(?<end>[0-9A-Fa-f]+)>\s*<(?<base>[0-9A-Fa-f]+)>", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BfRangeEntryRegex();

    [GeneratedRegex(@"\b[0-9]{2}(?:0[1-9]|1[0-2]|2[1-9]|3[0-2]|5[1-9]|6[0-2]|7[1-9]|8[0-2])(?:0[1-9]|[12][0-9]|3[01])\s*/\s*[0-9]{3,4}\b", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SlashedBirthNumberRegex();

    [GeneratedRegex(@"(?<prefix>(?:rodn[eé]\s*[cč][ií]slo|\br[cč]\b|[cč][ií]slo\s*poji[sš]t[eě]nce)\s*[:=]\s*)(?<digits>[0-9]{9,10})\b", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LabeledSlashlessNationalIdRegex();

    [GeneratedRegex(@"^(?:Pacient(?:ka)?|Jm[eé]no(?:\s+a\s+p[rř][ií]jmen[ií])?|Patient(?:\s+Name)?|Name|Пациент|ФИО)\s*[:=]\s*(?<val>.+)$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeaderNameRegex();

    [GeneratedRegex(@"^(?:Datum\s+narozen[ií]|Nar(?:\.|ozen[ií])|Date\s+of\s+Birth|DOB|Birth\s+Date|Дата\s+рождения)\s*[:=]\s*(?<val>.+)$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeaderDobRegex();

    [GeneratedRegex(@"^(?:Datum\s+odb[eě]ru|Odb[eě]r|Specimen\s+(?:Collected|Date)|Collected(?:\s+At)?|Collection\s+Date|Дата\s+(?:взятия(?:\s+биоматериала)?|сбора))\s*[:=]\s*(?<val>.+)$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeaderSpecimenDateRegex();

    [GeneratedRegex(@"^(?:Laborato[rř]|Pracovi[sš]t[eě]|Laboratory|Facility|Лаборатория)\s*[:=]\s*(?<val>.+)$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeaderFacilityRegex();

    [GeneratedRegex(
        @"^(?<name>[^\d<>≤≥:=]+?(?:\([A-Za-zА-Яа-я0-9]+\))?)\s*[:|\t ]+\s*(?<comp><=|>=|<|>|=)?\s*(?<val>\d+(?:[.,]\d+)?)\s+(?<unit>(?:10\^[0-9]+/[A-Za-zА-Яа-я]+|10\*[0-9]+/[A-Za-zА-Яа-я]+|x10\^[0-9]+/[A-Za-zА-Яа-я]+|[A-Za-zА-Яа-яµμ%]+(?:/[A-Za-zА-Яа-я0-9.,_{}]+)*))(?:\s+\[?(?<range>(?:<=|>=|<|>)?\s*\d+(?:[.,]\d+)?(?:\s*[-–]\s*\d+(?:[.,]\d+)?)?)\]?)?(?:\s+(?<flag>HH|LL|H|L|N|A|\+\+|--|\+|↑|↓|\*))?\s*$",
        RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex LabRowPatternRegex();

    [GeneratedRegex(@"^(?<low>\d+(?:[.,]\d+)?)\s*[-–]\s*(?<high>\d+(?:[.,]\d+)?)$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ReferenceSpanRegex();

    [GeneratedRegex(@"^(?:<=|<)\s*(?<bound>\d+(?:[.,]\d+)?)$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ReferenceUpperOnlyRegex();

    [GeneratedRegex(@"^(?:>=|>)\s*(?<bound>\d+(?:[.,]\d+)?)$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ReferenceLowerOnlyRegex();
}
