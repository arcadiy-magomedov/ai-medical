namespace AiMedical.Domain.Ingestion;

/// <summary>
/// Pre-egress pixel privacy policy modes for raster scans and photos (<c>SPEC-10</c> Section 1.4, <c>H1</c>).
/// </summary>
public enum VisionEgressMode
{
    /// <summary>
    /// Default fail-closed mode: zero external pixel egress; raster scans remain encrypted locally.
    /// </summary>
    Disabled = 0,

    /// <summary>
    /// Permits vision extraction strictly against a loopback (<c>127.0.0.1</c> / <c>localhost</c> / <c>::1</c>) endpoint.
    /// </summary>
    LoopbackOnly = 1,

    /// <summary>
    /// Permits cloud Zero-Data-Retention vision extraction only after explicit user consent and metadata stripping.
    /// </summary>
    ZdrCloudWithConsent = 2,
}
