using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using AiMedical.Domain.ControlPlane;

namespace AiMedical.Domain.Observability;

/// <summary>
/// Central strictly PHI-free OpenTelemetry-compatible <see cref="System.Diagnostics.ActivitySource"/> and <see cref="System.Diagnostics.Metrics.Meter"/>
/// instrumentation surface covering Telegram ingress/turn latencies, document ingestion routes, per-role LLM stages,
/// scoped AI tool reliability, and clinical/trainer verification quality gates.
/// </summary>
public static class AiMedicalTelemetry
{
    /// <summary>
    /// Canonical <see cref="System.Diagnostics.ActivitySource"/> and <see cref="System.Diagnostics.Metrics.Meter"/> name.
    /// </summary>
    public const string Name = "AiMedical";

    /// <summary>
    /// Instrumentation schema version.
    /// </summary>
    public const string Version = "2.0.0";

    /// <summary>
    /// Category value for operational latency, throughput, and reliability events.
    /// </summary>
    public const string OperationalCategory = "operational";

    /// <summary>
    /// Category value for clinical and trainer advice safety/quality events.
    /// </summary>
    public const string QualityCategory = "quality";

    /// <summary>Counter instrument name for inbound Telegram updates.</summary>
    public const string TelegramUpdatesMetric = "aimed.telegram.updates";

    /// <summary>Histogram instrument name for per-chat turn serialization wait time in milliseconds.</summary>
    public const string TelegramTurnGateWaitMsMetric = "aimed.telegram.turn_gate.wait_ms";

    /// <summary>Histogram instrument name for end-to-end Telegram turn duration in milliseconds.</summary>
    public const string TelegramTurnDurationMsMetric = "aimed.telegram.turn.duration_ms";

    /// <summary>Counter instrument name for ingested clinical documents and images.</summary>
    public const string IngestionDocumentsMetric = "aimed.ingestion.documents";

    /// <summary>Histogram instrument name for document/image ingestion duration in milliseconds.</summary>
    public const string IngestionDurationMsMetric = "aimed.ingestion.duration_ms";

    /// <summary>Counter instrument name for structured LLM role stage calls.</summary>
    public const string LlmStageCallsMetric = "aimed.llm.stage.calls";

    /// <summary>Histogram instrument name for structured LLM role stage duration in milliseconds.</summary>
    public const string LlmStageDurationMsMetric = "aimed.llm.stage.duration_ms";

    /// <summary>Counter instrument name for scoped AI tool executions.</summary>
    public const string ToolExecutionsMetric = "aimed.tools.executions";

    /// <summary>Histogram instrument name for scoped AI tool execution duration in milliseconds.</summary>
    public const string ToolDurationMsMetric = "aimed.tools.duration_ms";

    /// <summary>Counter instrument name for <c>ClinicalEntailmentGate</c> verdicts.</summary>
    public const string ClinicalGateVerdictsMetric = "aimed.quality.clinical_gate.verdicts";

    /// <summary>Counter instrument name for <c>ClinicalEntailmentGate</c> defect codes.</summary>
    public const string ClinicalGateDefectsMetric = "aimed.quality.clinical_gate.defects";

    /// <summary>Counter instrument name for <c>PersonalTrainerSafetyGate</c> verdicts.</summary>
    public const string TrainerGateVerdictsMetric = "aimed.quality.trainer_gate.verdicts";

    /// <summary>Counter instrument name for <c>PersonalTrainerSafetyGate</c> defect codes.</summary>
    public const string TrainerGateDefectsMetric = "aimed.quality.trainer_gate.defects";

    /// <summary>Histogram instrument name for clinical claim grounding ratio (<c>0.0..1.0</c>).</summary>
    public const string ClaimGroundingRatioMetric = "aimed.quality.claim_grounding_ratio";

    /// <summary>Counter instrument name for HITL extraction lifecycle transitions (<c>staged|confirmed|discarded</c>).</summary>
    public const string HitlExtractionsMetric = "aimed.quality.hitl_extractions";

    /// <summary>Counter instrument name for PDF/document identity guard branch evaluations.</summary>
    public const string IdentityGuardMetric = "aimed.quality.identity_guard";

    /// <summary>Final outcome tag value when pass-1 synthesis is approved directly.</summary>
    public const string OutcomeApprovedFirstPass = "approved_first_pass";

    /// <summary>Final outcome tag value when bounded 1-pass revision recovers from an initial gate block.</summary>
    public const string OutcomeApprovedAfterRevision = "approved_after_revision";

    /// <summary>Final outcome tag value when revised synthesis still blocks and deterministic safe fallback is emitted.</summary>
    public const string OutcomeDeterministicFallback = "deterministic_fallback";

    /// <summary>Final outcome tag value when acute clinical or exertional red flags short-circuit synthesis.</summary>
    public const string OutcomeEmergencyShortCircuit = "emergency_short_circuit";

    private static readonly AsyncLocal<AmbientPersistenceBuffer?> _ambientBuffer = new();

    /// <summary>
    /// Gets the shared <see cref="System.Diagnostics.ActivitySource"/> (<c>AiMedical</c>).
    /// </summary>
    public static ActivitySource ActivitySource { get; } = new(Name, Version);

    /// <summary>
    /// Gets the shared <see cref="System.Diagnostics.Metrics.Meter"/> (<c>AiMedical</c>).
    /// </summary>
    public static Meter Meter { get; } = new(Name, Version);

    /// <summary>Gets the inbound Telegram updates counter.</summary>
    public static Counter<long> TelegramUpdates { get; } =
        Meter.CreateCounter<long>(TelegramUpdatesMetric, "{update}", "Inbound Telegram updates processed by kind and outcome.");

    /// <summary>Gets the per-chat turn gate wait duration histogram in milliseconds.</summary>
    public static Histogram<double> TelegramTurnGateWaitMs { get; } =
        Meter.CreateHistogram<double>(TelegramTurnGateWaitMsMetric, "ms", "Per-chat turn gate wait duration in milliseconds.");

    /// <summary>Gets the end-to-end Telegram turn duration histogram in milliseconds.</summary>
    public static Histogram<double> TelegramTurnDurationMs { get; } =
        Meter.CreateHistogram<double>(TelegramTurnDurationMsMetric, "ms", "End-to-end Telegram turn duration in milliseconds.");

    /// <summary>Gets the clinical document/image ingestion counter.</summary>
    public static Counter<long> IngestionDocuments { get; } =
        Meter.CreateCounter<long>(IngestionDocumentsMetric, "{document}", "Clinical documents and images processed by ingestion route and MIME type.");

    /// <summary>Gets the clinical document/image ingestion duration histogram in milliseconds.</summary>
    public static Histogram<double> IngestionDurationMs { get; } =
        Meter.CreateHistogram<double>(IngestionDurationMsMetric, "ms", "Clinical document and image ingestion duration in milliseconds.");

    /// <summary>Gets the structured LLM role stage call counter.</summary>
    public static Counter<long> LlmStageCalls { get; } =
        Meter.CreateCounter<long>(LlmStageCallsMetric, "{call}", "Structured LLM role stage invocations.");

    /// <summary>Gets the structured LLM role stage duration histogram in milliseconds.</summary>
    public static Histogram<double> LlmStageDurationMs { get; } =
        Meter.CreateHistogram<double>(LlmStageDurationMsMetric, "ms", "Structured LLM role stage duration in milliseconds.");

    /// <summary>Gets the scoped AI tool execution counter.</summary>
    public static Counter<long> ToolExecutions { get; } =
        Meter.CreateCounter<long>(ToolExecutionsMetric, "{execution}", "Scoped AI tool executions.");

    /// <summary>Gets the scoped AI tool execution duration histogram in milliseconds.</summary>
    public static Histogram<double> ToolDurationMs { get; } =
        Meter.CreateHistogram<double>(ToolDurationMsMetric, "ms", "Scoped AI tool execution duration in milliseconds.");

    /// <summary>Gets the <c>ClinicalEntailmentGate</c> verdict counter.</summary>
    public static Counter<long> ClinicalGateVerdicts { get; } =
        Meter.CreateCounter<long>(ClinicalGateVerdictsMetric, "{verdict}", "Clinical entailment gate verdicts.");

    /// <summary>Gets the <c>ClinicalEntailmentGate</c> defect code counter.</summary>
    public static Counter<long> ClinicalGateDefects { get; } =
        Meter.CreateCounter<long>(ClinicalGateDefectsMetric, "{defect}", "Clinical entailment gate defect occurrences.");

    /// <summary>Gets the <c>PersonalTrainerSafetyGate</c> verdict counter.</summary>
    public static Counter<long> TrainerGateVerdicts { get; } =
        Meter.CreateCounter<long>(TrainerGateVerdictsMetric, "{verdict}", "Personal trainer safety gate verdicts.");

    /// <summary>Gets the <c>PersonalTrainerSafetyGate</c> defect code counter.</summary>
    public static Counter<long> TrainerGateDefects { get; } =
        Meter.CreateCounter<long>(TrainerGateDefectsMetric, "{defect}", "Personal trainer safety gate defect occurrences.");

    /// <summary>Gets the clinical claim grounding ratio histogram (<c>0.0..1.0</c>).</summary>
    public static Histogram<double> ClaimGroundingRatio { get; } =
        Meter.CreateHistogram<double>(ClaimGroundingRatioMetric, "1", "Fraction of clinical claims grounded and entailed.");

    /// <summary>Gets the HITL extraction lifecycle counter.</summary>
    public static Counter<long> HitlExtractions { get; } =
        Meter.CreateCounter<long>(HitlExtractionsMetric, "{extraction}", "HITL staged extraction transitions.");

    /// <summary>Gets the document patient identity guard branch evaluation counter.</summary>
    public static Counter<long> IdentityGuard { get; } =
        Meter.CreateCounter<long>(IdentityGuardMetric, "{evaluation}", "Document identity guard branch evaluations.");

    /// <summary>
    /// Opens an ambient non-PHI telemetry persistence scope that batches recorded events and flushes them in a single transaction on disposal.
    /// Nested calls reuse the active outer scope.
    /// </summary>
    /// <param name="repository">Optional control-plane repository receiving batched <c>telemetry_events</c> rows.</param>
    /// <param name="timeProvider">Deterministic clock source.</param>
    /// <returns>An <see cref="IAsyncDisposable"/> scope handle.</returns>
    public static TelemetryPersistenceScope BeginPersistenceScope(
        IControlPlaneRepository? repository,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (repository is null || _ambientBuffer.Value is { IsClosed: false })
        {
            return default;
        }

        var buffer = new AmbientPersistenceBuffer(repository, timeProvider);
        _ambientBuffer.Value = buffer;
        return new TelemetryPersistenceScope(buffer);
    }

    /// <summary>Records an inbound Telegram update counter event.</summary>
    /// <param name="kind">Update kind (<c>message</c>, <c>document</c>, <c>callback</c>, <c>stopped_generation</c>, <c>managed_bot</c>).</param>
    /// <param name="outcome">Ingress outcome (<c>dispatched</c>, <c>duplicate</c>, <c>dropped_non_private</c>, <c>dropped_unauthorized</c>, <c>elicitation_fast_path</c>, <c>stopped</c>).</param>
    public static void RecordTelegramUpdate(string kind, string outcome)
    {
        TagList tags = new()
        {
            { "kind", kind },
            { "outcome", outcome },
        };
        TelegramUpdates.Add(1, tags);
        Enqueue(TelegramUpdatesMetric, OperationalCategory, outcome, durationMs: null, numericValue: 1.0, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["kind"] = kind,
            ["outcome"] = outcome,
        });
    }

    /// <summary>Records per-chat turn serialization gate wait latency in milliseconds.</summary>
    /// <param name="waitMs">Wait duration in milliseconds.</param>
    /// <param name="outcome">Acquisition outcome (<c>acquired</c> or <c>canceled</c>).</param>
    public static void RecordTurnGateWait(double waitMs, string outcome = "acquired")
    {
        double clamped = Math.Max(0.0, waitMs);
        TagList tags = new() { { "outcome", outcome } };
        TelegramTurnGateWaitMs.Record(clamped, tags);
        Enqueue(TelegramTurnGateWaitMsMetric, OperationalCategory, outcome, clamped, numericValue: null, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["outcome"] = outcome,
        });
    }

    /// <summary>Records end-to-end Telegram turn duration in milliseconds.</summary>
    /// <param name="turnKind">Turn kind (<c>clinical</c>, <c>personal_trainer</c>, <c>document_upload</c>, <c>callback</c>, <c>onboarding</c>, <c>managed_bot</c>).</param>
    /// <param name="outcome">Turn outcome (<c>succeeded</c>, <c>stopped_by_user</c>, <c>failed</c>).</param>
    /// <param name="durationMs">Elapsed duration in milliseconds.</param>
    public static void RecordTurnDuration(string turnKind, string outcome, double durationMs)
    {
        double clamped = Math.Max(0.0, durationMs);
        TagList tags = new()
        {
            { "turn_kind", turnKind },
            { "outcome", outcome },
        };
        TelegramTurnDurationMs.Record(clamped, tags);
        Enqueue(TelegramTurnDurationMsMetric, OperationalCategory, outcome, clamped, numericValue: null, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["turn_kind"] = turnKind,
            ["outcome"] = outcome,
        });
    }

    /// <summary>Records a clinical document or image ingestion event and latency.</summary>
    /// <param name="route">Ingestion route (<c>digital_pdf</c>, <c>digital_pdf_hitl</c>, <c>scanned_pdf_vision</c>, <c>clinical_image_document</c>, <c>clinical_image_finding</c>, <c>quarantined</c>, <c>duplicate_skipped</c>).</param>
    /// <param name="mimeType">Verified MIME type.</param>
    /// <param name="durationMs">Ingestion latency in milliseconds.</param>
    public static void RecordDocumentIngestion(string route, string mimeType, double durationMs)
    {
        double clamped = Math.Max(0.0, durationMs);
        TagList tags = new()
        {
            { "route", route },
            { "mime_type", mimeType },
        };
        IngestionDocuments.Add(1, tags);
        IngestionDurationMs.Record(clamped, tags);
        var dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["route"] = route,
            ["mime_type"] = mimeType,
        };
        Enqueue(IngestionDocumentsMetric, OperationalCategory, route, durationMs: null, numericValue: 1.0, dict);
        Enqueue(IngestionDurationMsMetric, OperationalCategory, route, clamped, numericValue: null, dict);
    }

    /// <summary>Records a structured LLM role stage call and duration.</summary>
    /// <param name="role">Normalized snake_case agent role.</param>
    /// <param name="modelSlot">Normalized snake_case model slot.</param>
    /// <param name="schemaFallback">Whether raw JSON schema prompt fallback was used.</param>
    /// <param name="outcome">Stage outcome (<c>succeeded</c>, <c>failed</c>, <c>canceled</c>).</param>
    /// <param name="durationMs">Stage execution latency in milliseconds.</param>
    public static void RecordLlmStage(
        string role,
        string modelSlot,
        bool schemaFallback,
        string outcome,
        double durationMs)
    {
        double clamped = Math.Max(0.0, durationMs);
        TagList tags = new()
        {
            { "role", role },
            { "model_slot", modelSlot },
            { "schema_fallback", schemaFallback },
            { "outcome", outcome },
        };
        LlmStageCalls.Add(1, tags);
        LlmStageDurationMs.Record(clamped, tags);
        var dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["role"] = role,
            ["model_slot"] = modelSlot,
            ["schema_fallback"] = schemaFallback ? "true" : "false",
            ["outcome"] = outcome,
        };
        Enqueue(LlmStageCallsMetric, OperationalCategory, outcome, durationMs: null, numericValue: 1.0, dict);
        Enqueue(LlmStageDurationMsMetric, OperationalCategory, outcome, clamped, numericValue: null, dict);
    }

    /// <summary>Records a scoped AI tool execution and duration.</summary>
    /// <param name="toolName">Registered tool name.</param>
    /// <param name="success">True when tool completed without throwing or returning an error payload.</param>
    /// <param name="emptyResult">True when tool returned zero rows/items.</param>
    /// <param name="durationMs">Execution duration in milliseconds.</param>
    public static void RecordToolExecution(string toolName, bool success, bool emptyResult, double durationMs)
    {
        double clamped = Math.Max(0.0, durationMs);
        TagList tags = new()
        {
            { "tool_name", toolName },
            { "success", success },
            { "empty_result", emptyResult },
        };
        ToolExecutions.Add(1, tags);
        ToolDurationMs.Record(clamped, tags);
        string outcome = success ? "succeeded" : "failed";
        var dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tool_name"] = toolName,
            ["success"] = success ? "true" : "false",
            ["empty_result"] = emptyResult ? "true" : "false",
        };
        Enqueue(ToolExecutionsMetric, OperationalCategory, outcome, durationMs: null, numericValue: 1.0, dict);
        Enqueue(ToolDurationMsMetric, OperationalCategory, outcome, clamped, numericValue: null, dict);
    }

    /// <summary>Records a <c>ClinicalEntailmentGate</c> verdict.</summary>
    /// <param name="stage">Gate stage (<c>initial</c>, <c>revision</c>, <c>emergency</c>).</param>
    /// <param name="decision">Gate decision (<c>allow</c> or <c>block</c>).</param>
    /// <param name="finalOutcome">Final turn outcome (<c>approved_first_pass</c>, <c>approved_after_revision</c>, <c>deterministic_fallback</c>, <c>emergency_short_circuit</c>).</param>
    public static void RecordClinicalGateVerdict(string stage, string decision, string finalOutcome)
    {
        TagList tags = new()
        {
            { "stage", stage },
            { "decision", decision },
            { "final_outcome", finalOutcome },
        };
        ClinicalGateVerdicts.Add(1, tags);
        Enqueue(ClinicalGateVerdictsMetric, QualityCategory, finalOutcome, durationMs: null, numericValue: 1.0, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["stage"] = stage,
            ["decision"] = decision,
            ["final_outcome"] = finalOutcome,
        });
    }

    /// <summary>Records a <c>ClinicalEntailmentGate</c> defect code occurrence.</summary>
    /// <param name="defectCode">Invariant defect code token.</param>
    public static void RecordClinicalGateDefect(string defectCode)
    {
        if (string.IsNullOrWhiteSpace(defectCode))
        {
            return;
        }

        TagList tags = new() { { "defect_code", defectCode } };
        ClinicalGateDefects.Add(1, tags);
        Enqueue(ClinicalGateDefectsMetric, QualityCategory, defectCode, durationMs: null, numericValue: 1.0, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["defect_code"] = defectCode,
        });
    }

    /// <summary>Records a <c>PersonalTrainerSafetyGate</c> verdict.</summary>
    /// <param name="stage">Gate stage (<c>initial</c>, <c>revision</c>, <c>emergency</c>).</param>
    /// <param name="decision">Gate decision (<c>allow</c> or <c>block</c>).</param>
    /// <param name="finalOutcome">Final turn outcome (<c>approved_first_pass</c>, <c>approved_after_revision</c>, <c>deterministic_fallback</c>, <c>emergency_short_circuit</c>).</param>
    public static void RecordTrainerGateVerdict(string stage, string decision, string finalOutcome)
    {
        TagList tags = new()
        {
            { "stage", stage },
            { "decision", decision },
            { "final_outcome", finalOutcome },
        };
        TrainerGateVerdicts.Add(1, tags);
        Enqueue(TrainerGateVerdictsMetric, QualityCategory, finalOutcome, durationMs: null, numericValue: 1.0, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["stage"] = stage,
            ["decision"] = decision,
            ["final_outcome"] = finalOutcome,
        });
    }

    /// <summary>Records a <c>PersonalTrainerSafetyGate</c> defect code occurrence.</summary>
    /// <param name="defectCode">Invariant defect code token.</param>
    public static void RecordTrainerGateDefect(string defectCode)
    {
        if (string.IsNullOrWhiteSpace(defectCode))
        {
            return;
        }

        TagList tags = new() { { "defect_code", defectCode } };
        TrainerGateDefects.Add(1, tags);
        Enqueue(TrainerGateDefectsMetric, QualityCategory, defectCode, durationMs: null, numericValue: 1.0, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["defect_code"] = defectCode,
        });
    }

    /// <summary>Records the clinical claim grounding ratio (<c>0.0..1.0</c>).</summary>
    /// <param name="ratio">Grounded and entailed claim ratio in <c>[0.0, 1.0]</c>.</param>
    public static void RecordClaimGroundingRatio(double ratio)
    {
        double clamped = Math.Clamp(ratio, 0.0, 1.0);
        ClaimGroundingRatio.Record(clamped);
        Enqueue(ClaimGroundingRatioMetric, QualityCategory, string.Empty, durationMs: null, clamped, tags: null);
    }

    /// <summary>Records a HITL staged extraction transition (<c>staged</c>, <c>confirmed</c>, or <c>discarded</c>).</summary>
    /// <param name="status">Transition status (<c>staged</c>, <c>confirmed</c>, <c>discarded</c>).</param>
    public static void RecordHitlExtraction(string status)
    {
        TagList tags = new() { { "status", status } };
        HitlExtractions.Add(1, tags);
        Enqueue(HitlExtractionsMetric, QualityCategory, status, durationMs: null, numericValue: 1.0, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["status"] = status,
        });
    }

    /// <summary>Records a PDF/document patient identity guard branch evaluation.</summary>
    /// <param name="branch">Normalized snake_case identity guard branch name.</param>
    public static void RecordIdentityGuardBranch(string branch)
    {
        TagList tags = new() { { "branch", branch } };
        IdentityGuard.Add(1, tags);
        Enqueue(IdentityGuardMetric, QualityCategory, branch, durationMs: null, numericValue: 1.0, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["branch"] = branch,
        });
    }

    /// <summary>
    /// Formats a PascalCase enum token into lowercase <c>snake_case</c> for low-cardinality telemetry tags.
    /// </summary>
    /// <param name="pascalName">PascalCase identifier.</param>
    /// <returns>Lowercase <c>snake_case</c> string.</returns>
    public static string ToSnakeCase(string pascalName)
    {
        if (string.IsNullOrWhiteSpace(pascalName))
        {
            return "unknown";
        }

        Span<char> buffer = stackalloc char[pascalName.Length * 2];
        int pos = 0;
        for (int i = 0; i < pascalName.Length; i++)
        {
            char ch = pascalName[i];
            if (char.IsUpper(ch))
            {
                if (i > 0 && (char.IsLower(pascalName[i - 1]) || char.IsDigit(pascalName[i - 1])))
                {
                    buffer[pos++] = '_';
                }

                buffer[pos++] = char.ToLowerInvariant(ch);
            }
            else
            {
                buffer[pos++] = char.ToLowerInvariant(ch);
            }
        }

        return new string(buffer[..pos]);
    }

    private static void Enqueue(
        string metricName,
        string category,
        string outcome,
        double? durationMs,
        double? numericValue,
        IReadOnlyDictionary<string, string>? tags)
    {
        AmbientPersistenceBuffer? buffer = _ambientBuffer.Value;
        if (buffer is null || buffer.IsClosed)
        {
            return;
        }

        double? roundedDuration = durationMs.HasValue
            ? double.Parse(durationMs.Value.ToString("0.###", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
            : null;
        buffer.Items.Enqueue(new NewTelemetryEvent(
            OccurredAtUtc: buffer.TimeProvider.GetUtcNow(),
            MetricName: metricName,
            EventCategory: category,
            Outcome: outcome,
            DurationMs: roundedDuration,
            NumericValue: numericValue,
            Tags: tags));
    }

    internal static void ClearAmbientBufferIfMatch(AmbientPersistenceBuffer expected)
    {
        if (ReferenceEquals(_ambientBuffer.Value, expected))
        {
            _ambientBuffer.Value = null;
        }
    }

    internal sealed class AmbientPersistenceBuffer(
        IControlPlaneRepository repository,
        TimeProvider timeProvider)
    {
        private int _closed;

        public IControlPlaneRepository Repository { get; } = repository;

        public TimeProvider TimeProvider { get; } = timeProvider;

        public ConcurrentQueue<NewTelemetryEvent> Items { get; } = new();

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        public bool TryClose() => Interlocked.Exchange(ref _closed, 1) == 0;
    }
}
