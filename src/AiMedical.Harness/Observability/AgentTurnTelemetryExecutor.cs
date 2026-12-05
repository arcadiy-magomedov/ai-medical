using System.Diagnostics;
using AiMedical.Domain.Observability;
using AiMedical.Harness.Abstractions;
using Microsoft.Extensions.Logging;

namespace AiMedical.Harness.Observability;

/// <summary>
/// Wraps <see cref="ICopilotAgentTransport.ExecuteStructuredTurnAsync{TResponse}"/> with PHI-free
/// <see cref="AiMedicalTelemetry"/> spans, counters, histograms, and structured <see cref="ILogger"/> stage logs.
/// </summary>
internal static partial class AgentTurnTelemetryExecutor
{
    private static readonly AsyncLocal<StageExecutionContext?> _activeContext = new();

    internal static StageExecutionContext? Current => _activeContext.Value;

    public static async Task<TResponse> ExecuteStageAsync<TResponse>(
        ICopilotAgentTransport transport,
        AgentTurnRequest request,
        TimeProvider timeProvider,
        ILogger logger,
        CancellationToken ct)
        where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        if (_activeContext.Value is not null)
        {
            return await transport.ExecuteStructuredTurnAsync<TResponse>(request, ct).ConfigureAwait(false);
        }

        string roleTag = AiMedicalTelemetry.ToSnakeCase(request.Role.ToString());
        string slotTag = AiMedicalTelemetry.ToSnakeCase(request.ModelSlot.ToString());
        var stageContext = new StageExecutionContext();
        _activeContext.Value = stageContext;
        long startTimestamp = timeProvider.GetTimestamp();
        string outcome = "succeeded";

        using Activity? activity = AiMedicalTelemetry.ActivitySource.StartActivity("aimed.llm.stage");
        _ = activity?.SetTag("aimed.llm.role", roleTag);
        _ = activity?.SetTag("aimed.llm.model_slot", slotTag);

        try
        {
            return await transport.ExecuteStructuredTurnAsync<TResponse>(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            outcome = "canceled";
            _ = activity?.SetStatus(ActivityStatusCode.Error, "canceled");
            throw;
        }
        catch (Exception ex)
        {
            outcome = "failed";
            _ = activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }
        finally
        {
            _activeContext.Value = null;
            double durationMs = timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
            bool schemaFallback = stageContext.SchemaFallbackUsed;
            int toolCount = stageContext.ToolCount;

            _ = activity?.SetTag("aimed.llm.schema_fallback", schemaFallback);
            _ = activity?.SetTag("aimed.llm.tool_count", toolCount);
            _ = activity?.SetTag("aimed.llm.outcome", outcome);

            AiMedicalTelemetry.RecordLlmStage(roleTag, slotTag, schemaFallback, outcome, durationMs);
            LogLlmStageCompleted(logger, roleTag, slotTag, outcome, schemaFallback, toolCount, durationMs);
        }
    }

    internal sealed class StageExecutionContext
    {
        private int _toolCount;
        private int _schemaFallbackUsed;

        public int ToolCount => Volatile.Read(ref _toolCount);

        public bool SchemaFallbackUsed => Volatile.Read(ref _schemaFallbackUsed) != 0;

        public void IncrementToolCount() => Interlocked.Increment(ref _toolCount);

        public void MarkSchemaFallbackUsed() => Interlocked.Exchange(ref _schemaFallbackUsed, 1);
    }

    [LoggerMessage(
        EventId = 4110,
        Level = LogLevel.Information,
        Message = "LLM stage {Role} ({ModelSlot}) finished with outcome '{Outcome}' in {DurationMs:0.0} ms (tools={ToolCount}, schemaFallback={SchemaFallback}).")]
    private static partial void LogLlmStageCompleted(
        ILogger logger,
        string role,
        string modelSlot,
        string outcome,
        bool schemaFallback,
        int toolCount,
        double durationMs);
}
