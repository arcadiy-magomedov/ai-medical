namespace AiMedical.Harness.Clinical;

/// <summary>One scrubbed patient message and the corresponding conversational reply.</summary>
/// <param name="AtUtc">Turn timestamp.</param>
/// <param name="Message">Patient's own words.</param>
/// <param name="Reply">Patient-facing reply, without transport markup or notices.</param>
public sealed record ClinicalExchange(DateTimeOffset AtUtc, string Message, string Reply);
