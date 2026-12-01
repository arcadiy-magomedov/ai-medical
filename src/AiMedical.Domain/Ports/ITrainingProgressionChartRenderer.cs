namespace AiMedical.Domain.Ports;

/// <summary>
/// Renders Personal Trainer strength, tonnage, bodyweight, and pain-flag progression charts strictly into in-memory PNG byte buffers (<see cref="ReadOnlyMemory{T}"/>),
/// never writing unencrypted image files to disk (ADR-007, ADR-009 &amp; ADR-010).
/// </summary>
public interface ITrainingProgressionChartRenderer
{
    /// <summary>
    /// Renders a high-DPI Personal Trainer progression chart as an in-memory PNG buffer.
    /// </summary>
    /// <param name="spec">Localized training progression chart specification.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>In-memory PNG bytes (<see cref="ReadOnlyMemory{T}"/>).</returns>
    Task<ReadOnlyMemory<byte>> RenderProgressionChartPngAsync(
        TrainingProgressionChartSpecDto spec,
        CancellationToken ct);
}
