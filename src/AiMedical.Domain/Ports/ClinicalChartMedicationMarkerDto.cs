namespace AiMedical.Domain.Ports;

/// <summary>
/// Represents a medication start, titration, or discontinuation marker plotted on the bottom timeline track of a biomarker chart.
/// </summary>
/// <param name="EventAtUtc">UTC timestamp of the medication transition.</param>
/// <param name="Label">Short label (for example, <c>+Rosuvastatin 10mg</c> or <c>-Ibuprofen</c>).</param>
/// <param name="IsStop">Whether the marker denotes stopping/pausing a medication.</param>
public sealed record ClinicalChartMedicationMarkerDto(
    DateTimeOffset EventAtUtc,
    string Label,
    bool IsStop = false);
