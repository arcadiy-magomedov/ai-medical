using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace AiMedical.Harness.Sandbox;

/// <summary>
/// Hardened cooperative JavaScript scratchpad (<c>code_exec</c>) built on pinned <c>Jint 4.x</c> (<c>SPEC-11</c> Part B.2, <c>H2</c> &amp; <c>H4</c>).
/// Disables CLR interop, removes <c>Date</c> and <c>Math.random</c>, deeply freezes detached JSON <c>data</c>/<c>results</c> snapshots,
/// enforces statement/memory/recursion/timeout caps, and tags all outputs <c>exploratory_untrusted</c>.
/// </summary>
public static class DeterministicJsSandbox
{
    /// <summary>
    /// Mandatory trust classification preventing <c>code_exec</c> outputs from minting <c>CalculationProvenanceId</c>s.
    /// </summary>
    public const string ExploratoryUntrustedTag = "exploratory_untrusted";

    /// <summary>
    /// Maximum allowed JavaScript source length (8 KiB).
    /// </summary>
    public const int MaxScriptChars = 8192;

    /// <summary>
    /// Maximum captured output characters (16 KiB).
    /// </summary>
    public const int MaxOutputChars = 16384;

    private static readonly SemaphoreSlim _concurrencyGate = new(4, 4);

    private const string SandboxPreludeJs = """
        const __deepFreeze = (obj) => {
          if (obj && typeof obj === 'object' && !Object.isFrozen(obj)) {
            Object.freeze(obj);
            for (const key of Object.keys(obj)) {
              __deepFreeze(obj[key]);
            }
          }
          return obj;
        };
        const __fmt = (v) => {
          if (typeof v === 'string') return v;
          try { const s = JSON.stringify(v); return s === undefined ? String(v) : s; } catch (e) { return String(v); }
        };
        const __log = (...args) => __emit(args.map(__fmt).join(' '));
        globalThis.console = Object.freeze({ log: __log, info: __log, warn: __log, error: __log });
        const __disabledClock = function() {
          throw new Error('Non-deterministic Date and Math.random are disabled in the clinical sandbox.');
        };
        globalThis.Date = __disabledClock;
        if (globalThis.Math) {
          globalThis.Math.random = __disabledClock;
        }
        const __parsed = JSON.parse(globalThis.__inputs_json);
        delete globalThis.__inputs_json;
        globalThis.data = __deepFreeze(__parsed.data ?? []);
        globalThis.results = __deepFreeze(__parsed.results ?? {});
        """;

    /// <summary>
    /// Executes an exploratory JavaScript snippet over detached frozen JSON snapshots of <paramref name="data"/> and <paramref name="results"/>.
    /// </summary>
    /// <param name="code">JavaScript source (<c>&lt;= 8192</c> chars).</param>
    /// <param name="data">Primary observation/record snapshot.</param>
    /// <param name="results">Optional prior tool result snapshot.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Bounded <see cref="SandboxExecutionResult"/> tagged <c>exploratory_untrusted</c>.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Sandbox boundary translates engine exceptions into structured exit codes without crashing the turn.")]
    public static async Task<SandboxExecutionResult> ExecuteAsync(
        string code,
        object? data = null,
        object? results = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return new SandboxExecutionResult(1, "Error: script must not be empty.", false);
        }

        if (code.Length > MaxScriptChars)
        {
            return new SandboxExecutionResult(1, $"Error: script exceeds maximum length of {MaxScriptChars} characters.", false);
        }

        string inputsJson = JsonSerializer.Serialize(new { data = data ?? Array.Empty<object>(), results = results ?? new object() });
        await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return RunSynchronouslyInsideEngine(code, inputsJson, ct);
        }
        finally
        {
            _ = _concurrencyGate.Release();
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Catches managed Jint runtime limits and syntax/execution errors into deterministic exit codes.")]
    private static SandboxExecutionResult RunSynchronouslyInsideEngine(string code, string inputsJson, CancellationToken ct)
    {
        StringBuilder output = new();
        bool truncated = false;

        void EmitLine(string? text)
        {
            string line = (text ?? string.Empty) + "\n";
            int room = MaxOutputChars - output.Length;
            if (room <= 0)
            {
                truncated = true;
                return;
            }

            if (line.Length > room)
            {
                output.Append(line.AsSpan(0, room));
                truncated = true;
                return;
            }

            output.Append(line);
        }

        using Engine engine = CreateHardenedEngine(ct);
        try
        {
            engine.SetValue("__emit", new Action<string?>(EmitLine));
            engine.SetValue("__inputs_json", inputsJson);
            _ = engine.Evaluate(SandboxPreludeJs);

            JsValue lastVal = EvaluateWithTopLevelReturnSupport(engine, code);
            AppendFinalExpressionIfDefined(engine, lastVal, EmitLine);
            return new SandboxExecutionResult(0, output.ToString(), truncated);
        }
        catch (TimeoutException)
        {
            EmitLine("Error: script exceeded 5-second execution deadline.");
            return new SandboxExecutionResult(124, output.ToString(), truncated);
        }
        catch (StatementsCountOverflowException)
        {
            EmitLine("Error: script exceeded maximum statement budget (100,000).");
            return new SandboxExecutionResult(124, output.ToString(), truncated);
        }
        catch (MemoryLimitExceededException)
        {
            EmitLine("Error: script exceeded 64 MiB sandbox memory limit.");
            return new SandboxExecutionResult(1, output.ToString(), truncated);
        }
        catch (JavaScriptException jsEx)
        {
            EmitLine($"JavaScriptError: {jsEx.Message}");
            return new SandboxExecutionResult(1, output.ToString(), truncated);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            EmitLine($"SandboxError: {ex.GetType().Name}: {ex.Message}");
            return new SandboxExecutionResult(1, output.ToString(), truncated);
        }
    }

    private static Engine CreateHardenedEngine(CancellationToken ct) =>
        new(options =>
        {
            options.Strict();
            options.Culture(CultureInfo.InvariantCulture);
            options.TimeZone = TimeZoneInfo.Utc;
            options.LimitRecursion(64);
            options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(250));
            options.LimitMemory(64L * 1024L * 1024L);
            options.MaxStatements(100_000);
            options.TimeoutInterval(TimeSpan.FromSeconds(5));
            options.CancellationToken(ct);
        });

    private static JsValue EvaluateWithTopLevelReturnSupport(Engine engine, string code)
    {
        try
        {
            return engine.Evaluate(code);
        }
        catch (Exception ex) when (ex.Message.Contains("return", StringComparison.OrdinalIgnoreCase))
        {
            return engine.Evaluate($"(() => {{\n{code}\n}})()");
        }
    }

    private static void AppendFinalExpressionIfDefined(Engine engine, JsValue lastVal, Action<string?> emitLine)
    {
        if (lastVal.IsUndefined() || lastVal.IsNull())
        {
            return;
        }

        if (lastVal.IsString())
        {
            emitLine(lastVal.AsString());
            return;
        }

        engine.SetValue("__last_val", lastVal);
        JsValue json = engine.Evaluate("JSON.stringify(__last_val)");
        if (!json.IsUndefined())
        {
            emitLine(json.AsString());
        }
    }
}
