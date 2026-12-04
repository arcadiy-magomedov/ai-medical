namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Multi-band PDF page scan classification result (<c>SPEC-10</c> Section 1, <c>M4</c>).
/// </summary>
/// <param name="PageNumber">1-based PDF page number.</param>
/// <param name="Route">Selected extraction route.</param>
/// <param name="TextLayerCharCount">Character count in the embedded text layer.</param>
/// <param name="RasterImageAreaFraction">Fraction of page area covered by embedded raster images (<c>[0, 1]</c>).</param>
/// <param name="OverlaidVerticalBandCount">Distinct vertical row bands containing text overlaid on dominant images.</param>
/// <param name="OverlaidNumericTokenCount">Numeric tokens overlaid inside dominant image bounds.</param>
/// <param name="ExtractedTextLayer">Extracted page text layer.</param>
public sealed record PdfPageScanClassification(
    int PageNumber,
    PageExtractionRoute Route,
    int TextLayerCharCount,
    decimal RasterImageAreaFraction,
    int OverlaidVerticalBandCount,
    int OverlaidNumericTokenCount,
    string ExtractedTextLayer);
