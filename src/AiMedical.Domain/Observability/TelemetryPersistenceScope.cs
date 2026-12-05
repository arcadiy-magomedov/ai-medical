using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Domain.Observability;

/// <summary>
/// Disposable handle that flushes buffered non-PHI telemetry events to <see cref="AiMedical.Domain.ControlPlane.IControlPlaneRepository"/> when the root scope exits.
/// </summary>
[SuppressMessage("Performance", "CA1815:Override equals and operator equals on value types", Justification = "Ephemeral async-disposable scope handle.")]
public readonly struct TelemetryPersistenceScope : IAsyncDisposable
{
    private readonly AiMedicalTelemetry.AmbientPersistenceBuffer? _ownedBuffer;

    internal TelemetryPersistenceScope(AiMedicalTelemetry.AmbientPersistenceBuffer ownedBuffer)
    {
        _ownedBuffer = ownedBuffer;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_ownedBuffer is null || !_ownedBuffer.TryClose())
        {
            return ValueTask.CompletedTask;
        }

        AiMedicalTelemetry.ClearAmbientBufferIfMatch(_ownedBuffer);
        if (_ownedBuffer.Items.IsEmpty)
        {
            return ValueTask.CompletedTask;
        }

        List<AiMedical.Domain.ControlPlane.NewTelemetryEvent> batch = [.. _ownedBuffer.Items];
        return new ValueTask(FlushBatchSafelyAsync(_ownedBuffer.Repository, batch));
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Telemetry persistence is best-effort and must never abort clinical or bot execution.")]
    private static async Task FlushBatchSafelyAsync(
        AiMedical.Domain.ControlPlane.IControlPlaneRepository repository,
        List<AiMedical.Domain.ControlPlane.NewTelemetryEvent> batch)
    {
        try
        {
            await repository
                .AppendTelemetryEventsBatchAsync(batch, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Best-effort telemetry persistence must never surface errors into clinical turns.
        }
    }
}
