using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AiMedical.Storage.Charts;

internal sealed class PngRasterCanvas
{
    private const int MinDimension = 240;
    private const int MaxDimension = 4096;

    private static readonly byte[] _pngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] _crc32Table = BuildIeee8023Crc32Table();

    private readonly byte[] _pixels;

    public PngRasterCanvas(int width, int height)
    {
        if (width is < MinDimension or > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Canvas width must be between {MinDimension} and {MaxDimension} pixels.");
        }

        if (height is < MinDimension or > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(height), $"Canvas height must be between {MinDimension} and {MaxDimension} pixels.");
        }

        Width = width;
        Height = height;
        _pixels = new byte[width * height * 4];
    }

    public int Width { get; }

    public int Height { get; }

    public void Clear(RgbaColor color) =>
        FillRect(0, 0, Width, Height, color);

    public void BlendPixel(int x, int y, RgbaColor src)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height || src.A == 0)
        {
            return;
        }

        int offset = ((y * Width) + x) * 4;
        if (src.A == 255)
        {
            _pixels[offset] = src.R;
            _pixels[offset + 1] = src.G;
            _pixels[offset + 2] = src.B;
            _pixels[offset + 3] = 255;
            return;
        }

        int alpha = src.A;
        int invAlpha = 255 - alpha;
        _pixels[offset] = (byte)(((src.R * alpha) + (_pixels[offset] * invAlpha) + 127) / 255);
        _pixels[offset + 1] = (byte)(((src.G * alpha) + (_pixels[offset + 1] * invAlpha) + 127) / 255);
        _pixels[offset + 2] = (byte)(((src.B * alpha) + (_pixels[offset + 2] * invAlpha) + 127) / 255);
        _pixels[offset + 3] = 255;
    }

    public void FillRect(int x, int y, int width, int height, RgbaColor color)
    {
        if (width <= 0 || height <= 0 || color.A == 0)
        {
            return;
        }

        int xStart = Math.Max(0, x);
        int yStart = Math.Max(0, y);
        int xEnd = Math.Min(Width, x + width);
        int yEnd = Math.Min(Height, y + height);

        for (int py = yStart; py < yEnd; py++)
        {
            for (int px = xStart; px < xEnd; px++)
            {
                BlendPixel(px, py, color);
            }
        }
    }

    public void DrawRectBorder(int x, int y, int width, int height, int thickness, RgbaColor color)
    {
        if (width <= 0 || height <= 0 || thickness <= 0)
        {
            return;
        }

        FillRect(x, y, width, thickness, color);
        FillRect(x, y + height - thickness, width, thickness, color);
        FillRect(x, y, thickness, height, color);
        FillRect(x + width - thickness, y, thickness, height, color);
    }

    public void DrawDashedHorizontalLine(
        int x0,
        int x1,
        int y,
        int dashLength,
        int gapLength,
        int thickness,
        RgbaColor color)
    {
        int start = Math.Min(x0, x1);
        int end = Math.Max(x0, x1);
        int step = Math.Max(1, dashLength + gapLength);

        for (int x = start; x <= end; x += step)
        {
            int segWidth = Math.Min(dashLength, end - x + 1);
            FillRect(x, y - (thickness / 2), segWidth, thickness, color);
        }
    }

    public void DrawThickLine(int x0, int y0, int x1, int y1, int thickness, RgbaColor color)
    {
        int radius = Math.Max(0, (thickness - 1) / 2);
        int dx = Math.Abs(x1 - x0);
        int dy = -Math.Abs(y1 - y0);
        int sx = x0 < x1 ? 1 : -1;
        int sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;

        int cx = x0;
        int cy = y0;
        while (true)
        {
            if (radius == 0)
            {
                BlendPixel(cx, cy, color);
            }
            else
            {
                FillCircle(cx, cy, radius, color);
            }

            if (cx == x1 && cy == y1)
            {
                break;
            }

            int e2 = 2 * err;
            if (e2 >= dy)
            {
                err += dy;
                cx += sx;
            }

            if (e2 <= dx)
            {
                err += dx;
                cy += sy;
            }
        }
    }

    public void FillCircle(int cx, int cy, int radius, RgbaColor color)
    {
        if (radius <= 0)
        {
            BlendPixel(cx, cy, color);
            return;
        }

        int rSq = radius * radius;
        for (int dy = -radius; dy <= radius; dy++)
        {
            int y = cy + dy;
            if ((uint)y >= (uint)Height)
            {
                continue;
            }

            int dySq = dy * dy;
            for (int dx = -radius; dx <= radius; dx++)
            {
                if ((dx * dx) + dySq <= rSq)
                {
                    BlendPixel(cx + dx, y, color);
                }
            }
        }
    }

    public void DrawCircleRing(int cx, int cy, int outerRadius, int innerRadius, RgbaColor color)
    {
        int outSq = outerRadius * outerRadius;
        int inSq = Math.Max(0, innerRadius) * Math.Max(0, innerRadius);

        for (int dy = -outerRadius; dy <= outerRadius; dy++)
        {
            int y = cy + dy;
            if ((uint)y >= (uint)Height)
            {
                continue;
            }

            int dySq = dy * dy;
            for (int dx = -outerRadius; dx <= outerRadius; dx++)
            {
                int distSq = (dx * dx) + dySq;
                if (distSq <= outSq && distSq >= inSq)
                {
                    BlendPixel(cx + dx, y, color);
                }
            }
        }
    }

    public void FillDiamond(int cx, int cy, int radius, RgbaColor color)
    {
        for (int dy = -radius; dy <= radius; dy++)
        {
            int span = radius - Math.Abs(dy);
            for (int dx = -span; dx <= span; dx++)
            {
                BlendPixel(cx + dx, cy + dy, color);
            }
        }
    }

    public static int MeasureTextWidth(string? text, int scale)
    {
        if (string.IsNullOrEmpty(text) || scale <= 0)
        {
            return 0;
        }

        int charAdvance = (MultilingualBitmapFont.GlyphWidth + 1) * scale;
        return (text.Length * charAdvance) - scale;
    }

    public void DrawText(int x, int y, string? text, int scale, RgbaColor color, int? maxWidthPixels = null)
    {
        if (string.IsNullOrEmpty(text) || scale <= 0)
        {
            return;
        }

        string effective = TruncateToWidth(text, scale, maxWidthPixels);
        int cursorX = x;
        int advance = (MultilingualBitmapFont.GlyphWidth + 1) * scale;

        foreach (char ch in effective)
        {
            byte[] glyph = MultilingualBitmapFont.GetGlyph(ch);
            DrawGlyph(cursorX, y, glyph, scale, color);
            cursorX += advance;
        }
    }

    public void DrawTextCentered(int centerX, int y, string? text, int scale, RgbaColor color, int? maxWidthPixels = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string effective = TruncateToWidth(text, scale, maxWidthPixels);
        int width = MeasureTextWidth(effective, scale);
        DrawText(centerX - (width / 2), y, effective, scale, color);
    }

    public void DrawTextRightAligned(int rightX, int y, string? text, int scale, RgbaColor color, int? maxWidthPixels = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string effective = TruncateToWidth(text, scale, maxWidthPixels);
        int width = MeasureTextWidth(effective, scale);
        DrawText(rightX - width, y, effective, scale, color);
    }

    public ReadOnlyMemory<byte> EncodeToPng()
    {
        using MemoryStream output = new();
        output.Write(_pngSignature, 0, _pngSignature.Length);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[..4], (uint)Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.Slice(4, 4), (uint)Height);
        ihdr[8] = 8; // 8 bits per channel
        ihdr[9] = 6; // RGBA truecolor with alpha
        ihdr[10] = 0; // deflate/inflate compression
        ihdr[11] = 0; // adaptive filtering
        ihdr[12] = 0; // non-interlaced
        WriteChunk(output, "IHDR"u8, ihdr);

        byte[] compressedIdat = CompressScanlinesSubFiltered();
        WriteChunk(output, "IDAT"u8, compressedIdat);

        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static string TruncateToWidth(string text, int scale, int? maxWidthPixels)
    {
        string normalized = text.Normalize(NormalizationForm.FormC);
        if (!maxWidthPixels.HasValue || MeasureTextWidth(normalized, scale) <= maxWidthPixels.Value)
        {
            return normalized;
        }

        int charAdvance = (MultilingualBitmapFont.GlyphWidth + 1) * scale;
        int maxChars = Math.Max(1, maxWidthPixels.Value / Math.Max(1, charAdvance));
        if (normalized.Length <= maxChars)
        {
            return normalized;
        }

        return maxChars > 3
            ? string.Concat(normalized.AsSpan(0, maxChars - 3), "...")
            : normalized[..maxChars];
    }

    private void DrawGlyph(int x, int y, byte[] rows, int scale, RgbaColor color)
    {
        for (int row = 0; row < MultilingualBitmapFont.GlyphHeight; row++)
        {
            byte bits = rows[row];
            if (bits == 0)
            {
                continue;
            }

            for (int col = 0; col < MultilingualBitmapFont.GlyphWidth; col++)
            {
                if ((bits & (1 << (7 - col))) != 0)
                {
                    FillRect(x + (col * scale), y + (row * scale), scale, scale, color);
                }
            }
        }
    }

    private byte[] CompressScanlinesSubFiltered()
    {
        int rowStride = Width * 4;
        byte[] filteredRow = new byte[1 + rowStride];
        filteredRow[0] = 1; // PNG Filter Type 1: Sub

        using MemoryStream compressedStream = new();
        using (ZLibStream zlib = new(compressedStream, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < Height; y++)
            {
                int srcRowStart = y * rowStride;
                for (int i = 0; i < rowStride; i++)
                {
                    byte current = _pixels[srcRowStart + i];
                    byte left = i >= 4 ? _pixels[srcRowStart + i - 4] : (byte)0;
                    filteredRow[1 + i] = unchecked((byte)(current - left));
                }

                zlib.Write(filteredRow, 0, filteredRow.Length);
            }
        }

        return compressedStream.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> chunkTypeAscii, ReadOnlySpan<byte> data)
    {
        Span<byte> lengthBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lengthBuf, (uint)data.Length);
        output.Write(lengthBuf);
        output.Write(chunkTypeAscii);
        if (!data.IsEmpty)
        {
            output.Write(data);
        }

        uint crc = ComputeIeee8023Crc32(chunkTypeAscii, data);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        output.Write(crcBuf);
    }

    private static uint ComputeIeee8023Crc32(ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> payload)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < typeBytes.Length; i++)
        {
            crc = _crc32Table[(crc ^ typeBytes[i]) & 0xFF] ^ (crc >> 8);
        }

        for (int i = 0; i < payload.Length; i++)
        {
            crc = _crc32Table[(crc ^ payload[i]) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildIeee8023Crc32Table()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
