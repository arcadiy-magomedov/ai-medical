namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents a strictly PHI-free operational or clinical quality telemetry event to persist in <c>control.db.telemetry_events</c>.
/// </summary>
/// <param name="OccurredAtUtc">UTC timestamp when the event was recorded.</param>
/// <param name="MetricName">Canonical <c>AiMedicalTelemetry</c> instrument name (for example, <c>aimed.llm.stage.duration_ms</c>).</param>
/// <param name="EventCategory">Event category (<c>operational</c> or <c>quality</c>).</param>
/// <param name="Outcome">Normalized low-cardinality outcome token, or empty string when not applicable.</param>
/// <param name="DurationMs">Optional non-negative latency measurement in milliseconds.</param>
/// <param name="NumericValue">Optional scalar count or ratio value (for example, <c>1.0</c> or grounding ratio <c>0.0..1.0</c>).</param>
/// <param name="Tags">Optional strictly non-PHI low-cardinality key/value attributes.</param>
public sealed record NewTelemetryEvent(
    DateTimeOffset OccurredAtUtc,
    string MetricName,
    string EventCategory,
    string Outcome = "",
    double? DurationMs = null,
    double? NumericValue = null,
    IReadOnlyDictionary<string, string>? Tags = null);
