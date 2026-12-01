namespace AiMedical.Domain.Ports;

/// <summary>
/// Renders longitudinal biomarker and anthropometric charts strictly into in-memory PNG byte buffers (<see cref="ReadOnlyMemory{T}"/>),
/// never writing unencrypted image files to disk or calling external charting services (ADR-007).
/// </summary>
public interface IClinicalChartRenderer
{
    /// <summary>
    /// Renders a high-DPI longitudinal biomarker trend chart as an in-memory PNG buffer.
    /// </summary>
    /// <param name="spec">Localized biomarker chart specification.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>In-memory PNG bytes (<see cref="ReadOnlyMemory{T}"/>).</returns>
    Task<ReadOnlyMemory<byte>> RenderBiomarkerChartPngAsync(
        ClinicalBiomarkerChartSpecDto spec,
        CancellationToken ct);

    /// <summary>
    /// Renders a high-DPI adult weight/BMI trajectory or pediatric growth chart as an in-memory PNG buffer.
    /// </summary>
    /// <param name="spec">Localized anthropometric chart specification.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>In-memory PNG bytes (<see cref="ReadOnlyMemory{T}"/>).</returns>
    Task<ReadOnlyMemory<byte>> RenderAnthropometricChartPngAsync(
        ClinicalAnthropometricChartSpecDto spec,
        CancellationToken ct);
}
