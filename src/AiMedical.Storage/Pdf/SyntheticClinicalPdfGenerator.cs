using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace AiMedical.Storage.Pdf;

/// <summary>
/// Generates valid PDF 1.4 binary documents strictly in memory (<see cref="ReadOnlyMemory{T}"/>) for deterministic testing
/// across Czech, Russian, and English synthetic fixtures without ever writing <c>.pdf</c> files to disk.
/// </summary>
public static class SyntheticClinicalPdfGenerator
{
    /// <summary>
    /// Renders a valid PDF 1.4 byte buffer in memory from <paramref name="spec"/>.
    /// </summary>
    /// <param name="spec">Synthetic clinical PDF specification.</param>
    /// <returns>In-memory PDF 1.4 bytes.</returns>
    public static ReadOnlyMemory<byte> GeneratePdfBytes(SyntheticClinicalPdfSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.LabRows is null)
        {
            throw new ArgumentException("LabRows must not be null.", nameof(spec));
        }

        if (!string.IsNullOrWhiteSpace(spec.SyntheticBirthNumber)
            && !spec.SyntheticBirthNumber.Trim().EndsWith("/0000", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Synthetic birth numbers must use the reserved non-civil '/0000' test suffix.",
                nameof(spec));
        }

        List<string> logicalLines = BuildLogicalReportLines(spec);
        byte[] contentStreamPayload = BuildContentStreamBytes(logicalLines, spec.EncodeStringsAsUtf16Hex);

        byte[] encodedStream = spec.UseFlateCompression
            ? CompressWithZlib(contentStreamPayload)
            : contentStreamPayload;

        return AssemblePdfContainer(encodedStream, spec.UseFlateCompression);
    }

    private static List<string> BuildLogicalReportLines(SyntheticClinicalPdfSpec spec)
    {
        string lang = spec.LocaleTag?.Trim() ?? "en-US";
        bool isCs = lang.StartsWith("cs", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("cz", StringComparison.OrdinalIgnoreCase);
        bool isRu = lang.StartsWith("ru", StringComparison.OrdinalIgnoreCase);

        List<string> lines = [];
        AppendHeaderMetadataLines(lines, spec, isCs, isRu);
        foreach (SyntheticLabPdfRowSpec row in spec.LabRows)
        {
            lines.Add(FormatLabRowLine(row));
        }

        return lines;
    }

    private static void AppendHeaderMetadataLines(
        List<string> lines,
        SyntheticClinicalPdfSpec spec,
        bool isCs,
        bool isRu)
    {
        if (!string.IsNullOrWhiteSpace(spec.FacilityName))
        {
            string label = SelectLabel(isCs, isRu, "Laboratoř", "Лаборатория", "Laboratory");
            lines.Add($"{label}: {spec.FacilityName.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(spec.PatientFullName))
        {
            string label = SelectLabel(isCs, isRu, "Pacient", "Пациент", "Patient Name");
            lines.Add($"{label}: {spec.PatientFullName.Trim()}");
        }

        if (spec.PatientDateOfBirth is DateOnly dob)
        {
            string dobLabel = SelectLabel(isCs, isRu, "Datum narození", "Дата рождения", "Date of Birth");
            string dobFmt = isCs || isRu ? "dd.MM.yyyy" : "yyyy-MM-dd";
            lines.Add($"{dobLabel}: {dob.ToString(dobFmt, CultureInfo.InvariantCulture)}");
        }

        if (!string.IsNullOrWhiteSpace(spec.SyntheticBirthNumber))
        {
            lines.Add($"RČ: {spec.SyntheticBirthNumber.Trim()}");
        }

        if (spec.SpecimenCollectedAtUtc is DateTimeOffset specUtc)
        {
            DateTime utc = specUtc.UtcDateTime;
            string collectedLabel = SelectLabel(isCs, isRu, "Datum odběru", "Дата взятия биоматериала", "Specimen Collected");
            string formattedDate = isCs || isRu
                ? utc.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
                : utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            lines.Add($"{collectedLabel}: {formattedDate}");
        }
    }

    private static string SelectLabel(bool isCs, bool isRu, string csValue, string ruValue, string enValue)
    {
        if (isCs)
        {
            return csValue;
        }

        return isRu ? ruValue : enValue;
    }

    private static string FormatLabRowLine(SyntheticLabPdfRowSpec row)
    {
        StringBuilder rowBuilder = new();
        rowBuilder.Append(row.AnalyteLabel.Trim());
        rowBuilder.Append(": ");
        rowBuilder.Append(row.FormattedValue.Trim());
        rowBuilder.Append(' ');
        rowBuilder.Append(row.Unit.Trim());

        if (!string.IsNullOrWhiteSpace(row.ReferenceInterval))
        {
            rowBuilder.Append(' ');
            rowBuilder.Append(row.ReferenceInterval.Trim());
        }

        if (!string.IsNullOrWhiteSpace(row.AbnormalFlag))
        {
            rowBuilder.Append(' ');
            rowBuilder.Append(row.AbnormalFlag.Trim());
        }

        return rowBuilder.ToString();
    }

    private static byte[] BuildContentStreamBytes(List<string> lines, bool useUtf16Hex)
    {
        StringBuilder sb = new();
        sb.Append("BT\n/F1 11 Tf\n48 780 Td\n16 TL\n");

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (useUtf16Hex || line.Any(static c => c > 0x7E))
            {
                byte[] utf16Be = Encoding.BigEndianUnicode.GetBytes(line);
                sb.Append("<FEFF");
                sb.Append(Convert.ToHexString(utf16Be));
                sb.Append("> Tj\n");
            }
            else
            {
                string escaped = line
                    .Replace("\\", "\\\\", StringComparison.Ordinal)
                    .Replace("(", "\\(", StringComparison.Ordinal)
                    .Replace(")", "\\)", StringComparison.Ordinal);
                sb.Append('(');
                sb.Append(escaped);
                sb.Append(") Tj\n");
            }

            if (i + 1 < lines.Count)
            {
                sb.Append("T*\n");
            }
        }

        sb.Append("ET\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static byte[] CompressWithZlib(byte[] uncompressed)
    {
        using MemoryStream output = new();
        using (ZLibStream zlib = new(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(uncompressed, 0, uncompressed.Length);
        }

        return output.ToArray();
    }

    private static ReadOnlyMemory<byte> AssemblePdfContainer(byte[] streamBytes, bool isFlateCompressed)
    {
        using MemoryStream pdf = new();
        WriteAscii(pdf, "%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");

        long[] offsets = new long[6];

        offsets[1] = pdf.Position;
        WriteAscii(pdf, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        offsets[2] = pdf.Position;
        WriteAscii(pdf, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

        offsets[3] = pdf.Position;
        WriteAscii(pdf, "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n");

        offsets[4] = pdf.Position;
        string filterClause = isFlateCompressed ? " /Filter /FlateDecode" : string.Empty;
        WriteAscii(pdf, $"4 0 obj\n<< /Length {streamBytes.Length.ToString(CultureInfo.InvariantCulture)}{filterClause} >>\nstream\n");
        pdf.Write(streamBytes, 0, streamBytes.Length);
        WriteAscii(pdf, "\nendstream\nendobj\n");

        offsets[5] = pdf.Position;
        WriteAscii(pdf, "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");

        long xrefOffset = pdf.Position;
        WriteAscii(pdf, "xref\n0 6\n0000000000 65535 f \n");
        for (int objId = 1; objId <= 5; objId++)
        {
            WriteAscii(pdf, $"{offsets[objId].ToString("D10", CultureInfo.InvariantCulture)} 00000 n \n");
        }

        WriteAscii(pdf, $"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xrefOffset.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static void WriteAscii(Stream stream, string text)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }
}
