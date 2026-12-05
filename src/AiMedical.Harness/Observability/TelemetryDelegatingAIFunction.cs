using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AiMedical.Domain.Observability;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Observability;

/// <summary>
/// Wraps closure-pinned <see cref="AIFunction"/> instances so every tool execution emits strictly PHI-free
/// <c>aimed.tools.executions</c> and <c>aimed.tools.duration_ms</c> metrics and increments the enclosing stage tool counter.
/// </summary>
internal sealed class TelemetryDelegatingAIFunction(
    AIFunction innerFunction,
    TimeProvider timeProvider) : DelegatingAIFunction(innerFunction)
{
    public static IReadOnlyList<AIFunction> WrapAll(
        IReadOnlyList<AIFunction> tools,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (tools.Count == 0)
        {
            return tools;
        }

        var wrapped = new AIFunction[tools.Count];
        for (int i = 0; i < tools.Count; i++)
        {
            wrapped[i] = tools[i] is TelemetryDelegatingAIFunction
                ? tools[i]
                : new TelemetryDelegatingAIFunction(tools[i], timeProvider);
        }

        return wrapped;
    }

    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments,
        CancellationToken cancellationToken)
    {
        AgentTurnTelemetryExecutor.Current?.IncrementToolCount();
        long startTs = timeProvider.GetTimestamp();
        bool success = true;
        bool emptyResult = false;

        using Activity? activity = AiMedicalTelemetry.ActivitySource.StartActivity("aimed.tool.execute");
        _ = activity?.SetTag("aimed.tool.name", Name);

        try
        {
            object? result = await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
            (success, emptyResult) = ClassifyToolResult(result);
            return result;
        }
        catch (Exception ex)
        {
            success = false;
            emptyResult = true;
            _ = activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }
        finally
        {
            double durationMs = timeProvider.GetElapsedTime(startTs).TotalMilliseconds;
            _ = activity?.SetTag("aimed.tool.success", success);
            _ = activity?.SetTag("aimed.tool.empty_result", emptyResult);
            AiMedicalTelemetry.RecordToolExecution(Name, success, emptyResult, durationMs);
        }
    }

    private static (bool Success, bool EmptyResult) ClassifyToolResult(object? result)
    {
        if (result is null)
        {
            return (true, true);
        }

        if (result is JsonElement json)
        {
            return ClassifyJsonElement(json);
        }

        if (result is ICollection collection)
        {
            return (true, collection.Count == 0);
        }

        return ClassifyObjectProperties(result);
    }

    private static (bool Success, bool EmptyResult) ClassifyJsonElement(JsonElement json)
    {
        if (json.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return (true, true);
        }

        if (json.ValueKind == JsonValueKind.Array)
        {
            return (true, json.GetArrayLength() == 0);
        }

        if (json.ValueKind != JsonValueKind.Object)
        {
            return (true, false);
        }

        bool success = true;
        if ((json.TryGetProperty("IsSuccess", out JsonElement isSuccess) && isSuccess.ValueKind == JsonValueKind.False)
            || (json.TryGetProperty("isSuccess", out JsonElement isSuccessCamel) && isSuccessCamel.ValueKind == JsonValueKind.False)
            || (json.TryGetProperty("Error", out JsonElement err) && err.ValueKind == JsonValueKind.String))
        {
            success = false;
        }

        bool empty = (json.TryGetProperty("SeriesCount", out JsonElement sc) && sc.TryGetInt32(out int scVal) && scVal == 0)
            || (json.TryGetProperty("Series", out JsonElement series) && series.ValueKind == JsonValueKind.Array && series.GetArrayLength() == 0);
        return (success, empty);
    }

    private static (bool Success, bool EmptyResult) ClassifyObjectProperties(object result)
    {
        Type type = result.GetType();
        if (type.GetProperty("IsSuccess", BindingFlags.Public | BindingFlags.Instance)?.GetValue(result) is false
            || type.GetProperty("Error", BindingFlags.Public | BindingFlags.Instance)?.GetValue(result) is string { Length: > 0 })
        {
            return (false, false);
        }

        if (type.GetProperty("SeriesCount", BindingFlags.Public | BindingFlags.Instance)?.GetValue(result) is 0)
        {
            return (true, true);
        }

        if (type.GetProperty("Series", BindingFlags.Public | BindingFlags.Instance)?.GetValue(result) is ICollection { Count: 0 })
        {
            return (true, true);
        }

        return (true, false);
    }
}
