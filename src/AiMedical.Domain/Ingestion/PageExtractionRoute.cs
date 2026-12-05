namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Per-page routing decision produced by <c>PageScanClassifier</c> (<c>SPEC-10</c> Section 1, <c>M4</c>).
/// </summary>
public enum PageExtractionRoute
{
    /// <summary>
    /// Trusted born-digital text layer.
    /// </summary>
    BornDigitalLayer = 0,

    /// <summary>
    /// Thin text layer (&lt; 40 chars) or raster-dominated page (&gt;= 50% area) without multi-band numeric table proof.
    /// </summary>
    RasterScanOrPhoto = 1,

    /// <summary>
    /// Hybrid page carrying both non-trivial narrative text and large embedded imagery.
    /// </summary>
    HybridTextAndVision = 2,
}
