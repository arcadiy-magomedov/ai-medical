using System.Text.RegularExpressions;
using AiMedical.Domain.Ingestion;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace AiMedical.Storage.Pdf;

/// <summary>
/// Multi-band PDF page scan classifier (<c>SPEC-10</c> Section 1, <c>M4</c>) using <c>UglyToad.PdfPig</c>
/// to separate trusted born-digital text layers from rasterized scans hidden behind hospital letterheads or watermarks.
/// </summary>
public static partial class PageScanClassifier
{
    /// <summary>
    /// Minimum character count in a page's text layer before automatically treating it as a scan.
    /// </summary>
    public const int MinPageTextChars = 40;

    /// <summary>
    /// Raster image area fraction threshold triggering the multi-band numeric overlay proof.
    /// </summary>
    public const decimal ScanImageAreaFractionThreshold = 0.50m;

    /// <summary>
    /// Minimum distinct vertical text bands inside a dominant image required to trust the born-digital layer.
    /// </summary>
    public const int MinOverlaidVerticalBands = 3;

    /// <summary>
    /// Minimum numeric measurement-like tokens inside a dominant image required to trust the born-digital layer.
    /// </summary>
    public const int MinOverlaidNumericTokens = 3;

    /// <summary>
    /// Classifies each page of an in-memory PDF document into born-digital, raster-scan, or hybrid routes.
    /// </summary>
    /// <param name="pdfBytes">Raw PDF byte buffer.</param>
    /// <returns>Per-page <see cref="PdfPageScanClassification"/> list.</returns>
    public static IReadOnlyList<PdfPageScanClassification> ClassifyPdfPages(ReadOnlyMemory<byte> pdfBytes)
    {
        byte[] raw = pdfBytes.ToArray();
        using PdfDocument doc = PdfDocument.Open(raw);
        List<PdfPageScanClassification> pages = new(doc.NumberOfPages);

        for (int pageNo = 1; pageNo <= doc.NumberOfPages; pageNo++)
        {
            Page page = doc.GetPage(pageNo);
            pages.Add(ClassifySinglePage(page));
        }

        return pages;
    }

    private static PdfPageScanClassification ClassifySinglePage(Page page)
    {
        double pageArea = Math.Max(1.0, page.Width * page.Height);
        IReadOnlyList<IPdfImage> images = page.GetImages().ToList();
        List<PdfRectangle> imageRects = [.. images.Select(static img => img.BoundingBox)];

        double rawImgArea = imageRects.Sum(static r => Math.Max(0.0, r.Width * r.Height));
        decimal rasterFraction = (decimal)Math.Clamp(rawImgArea / pageArea, 0.0, 1.0);

        IReadOnlyList<Word> words = page.GetWords().ToList();
        string textLayer = BuildOrderedPageText(words, page.Text);
        int textChars = CountNonWhitespaceChars(textLayer);

        if (textChars < MinPageTextChars)
        {
            return new PdfPageScanClassification(
                page.Number, PageExtractionRoute.RasterScanOrPhoto, textChars,
                decimal.Round(rasterFraction, 4), 0, 0, textLayer);
        }

        if (rasterFraction < ScanImageAreaFractionThreshold)
        {
            return new PdfPageScanClassification(
                page.Number, PageExtractionRoute.BornDigitalLayer, textChars,
                decimal.Round(rasterFraction, 4), 0, 0, textLayer);
        }

        (int verticalBands, int numericTokens) = MeasureOverlaidContent(words, imageRects);
        PageExtractionRoute route = DetermineDominantRasterRoute(verticalBands, numericTokens, textChars);

        return new PdfPageScanClassification(
            PageNumber: page.Number,
            Route: route,
            TextLayerCharCount: textChars,
            RasterImageAreaFraction: decimal.Round(rasterFraction, 4),
            OverlaidVerticalBandCount: verticalBands,
            OverlaidNumericTokenCount: numericTokens,
            ExtractedTextLayer: textLayer);
    }

    private static PageExtractionRoute DetermineDominantRasterRoute(int verticalBands, int numericTokens, int textChars)
    {
        if (verticalBands >= MinOverlaidVerticalBands && numericTokens >= MinOverlaidNumericTokens)
        {
            return PageExtractionRoute.BornDigitalLayer;
        }

        return textChars >= 240 ? PageExtractionRoute.HybridTextAndVision : PageExtractionRoute.RasterScanOrPhoto;
    }

    private static (int VerticalBands, int NumericTokens) MeasureOverlaidContent(
        IReadOnlyList<Word> words,
        List<PdfRectangle> imageRects)
    {
        HashSet<int> bands = [];
        int numericCount = 0;

        foreach (Word w in words)
        {
            PdfPoint center = w.BoundingBox.Centroid;
            if (!IsPointInsideAnyImage(center, imageRects))
            {
                continue;
            }

            int bandBucket = (int)Math.Round(w.BoundingBox.Bottom / 8.0);
            bands.Add(bandBucket);
            if (HasMeasurementDigitRegex().IsMatch(w.Text))
            {
                numericCount++;
            }
        }

        return (bands.Count, numericCount);
    }

    private static bool IsPointInsideAnyImage(PdfPoint pt, List<PdfRectangle> rects) =>
        rects.Exists(r => pt.X >= r.Left && pt.X <= r.Right && pt.Y >= r.Bottom && pt.Y <= r.Top);

    private static string BuildOrderedPageText(IReadOnlyList<Word> words, string fallbackRawText)
    {
        if (words.Count == 0)
        {
            return fallbackRawText ?? string.Empty;
        }

        var lines = words
            .GroupBy(static w => (int)Math.Round(w.BoundingBox.Bottom / 5.0))
            .OrderByDescending(static g => g.Key)
            .Select(static g => string.Join(' ', g.OrderBy(static w => w.BoundingBox.Left).Select(static w => w.Text)));

        return string.Join('\n', lines);
    }

    private static int CountNonWhitespaceChars(string text) =>
        text.Count(static ch => !char.IsWhiteSpace(ch));

    [GeneratedRegex(@"\d", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HasMeasurementDigitRegex();
}
