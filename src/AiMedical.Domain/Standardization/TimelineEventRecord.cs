namespace AiMedical.Domain.Standardization;

/// <summary>
/// Indexed cross-modal transition in <c>medical.db.clinical_timeline_events</c> (<c>SPEC-09</c> Section 4.3).
/// </summary>
/// <param name="EventId">Canonical UUIDv7 event identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="EventDate">Event local date (<c>YYYY-MM-DD</c>).</param>
/// <param name="EventKind">Canonical event category.</param>
/// <param name="SeriesOrConceptKey">Associated <c>series_id</c>, <c>concept_key</c>, or <c>icpc3</c> code.</param>
/// <param name="Polarity">Assertion polarity (<c>present</c>, <c>absent_negated</c>, <c>resolved</c>).</param>
/// <param name="HeadlineScrubbed">PII-scrubbed concise event summary.</param>
/// <param name="StructuredPayloadJson">Structured JSON details.</param>
/// <param name="SourceRid">Primary provenance handle (<c>obs:&lt;id&gt;</c>, <c>med:&lt;id&gt;</c>, <c>doc:&lt;id&gt;#pN</c>, <c>wset:&lt;id&gt;</c>).</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
public sealed record TimelineEventRecord(
    Guid EventId,
    Guid PatientId,
    DateOnly EventDate,
    string EventKind,
    string SeriesOrConceptKey,
    string Polarity,
    string HeadlineScrubbed,
    string StructuredPayloadJson,
    string SourceRid,
    DateTimeOffset CreatedAtUtc);
