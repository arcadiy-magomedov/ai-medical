namespace AiMedical.Harness.Clinical;

/// <summary>Historical patient statement, never a verified diagnosis, laboratory result or prescription.</summary>
/// <param name="AtUtc">Time of the report, not necessarily the onset time.</param>
/// <param name="Quote">Scrubbed text from the patient's own message.</param>
public sealed record PatientReport(DateTimeOffset AtUtc, string Quote);
