namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Immutable row read from <c>control.db.telemetry_events</c> for offline operator diagnostics (<c>aimed telemetry summary</c>).
/// </summary>
/// <param name="TelemetryId">Monotonic primary key identifier.</param>
/// <param name="OccurredAtUtc">UTC timestamp when the event occurred.</param>
/// <param name="MetricName">Canonical <c>AiMedicalTelemetry</c> instrument name.</param>
/// <param name="EventCategory">Event category (<c>operational</c> or <c>quality</c>).</param>
/// <param name="Outcome">Normalized low-cardinality outcome token.</param>
/// <param name="DurationMs">Optional latency measurement in milliseconds.</param>
/// <param name="NumericValue">Optional scalar count or ratio measurement.</param>
/// <param name="Tags">Deserialized non-PHI key/value tag dictionary.</param>
public sealed record TelemetryEventRecord(
    long TelemetryId,
    DateTimeOffset OccurredAtUtc,
    string MetricName,
    string EventCategory,
    string Outcome,
    double? DurationMs,
    double? NumericValue,
    IReadOnlyDictionary<string, string> Tags);
