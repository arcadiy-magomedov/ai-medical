using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Training;

/// <summary>
/// Classifies the rolling 7-day vs 28-day Acute:Chronic Workload Ratio (<c>ACWR</c>) injury-risk zone.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<AcwrRiskZone>))]
[JsonConverter(typeof(JsonStringEnumConverter<AcwrRiskZone>))]
public enum AcwrRiskZone
{
    /// <summary>
    /// Fewer than 14 days or 4 sessions of baseline chronic training history (<c>ACWR</c> cold-start guard).
    /// </summary>
    [JsonStringEnumMemberName("insufficient_chronic_history")]
    InsufficientChronicHistory = 0,

    /// <summary>
    /// Coupled <c>ACWR &lt; 0.80m</c> (planned deload or reduced frequency).
    /// </summary>
    [JsonStringEnumMemberName("undertraining_or_deload")]
    UndertrainingOrDeload = 1,

    /// <summary>
    /// Coupled <c>ACWR</c> in <c>[0.80m, 1.30m]</c> progressive sweet spot.
    /// </summary>
    [JsonStringEnumMemberName("optimal_sweet_spot")]
    OptimalSweetSpot = 2,

    /// <summary>
    /// Coupled <c>ACWR</c> in <c>(1.30m, 1.50m]</c> caution zone.
    /// </summary>
    [JsonStringEnumMemberName("elevated_caution_zone")]
    ElevatedCautionZone = 3,

    /// <summary>
    /// Coupled <c>ACWR &gt; 1.50m</c> acute workload spike zone.
    /// </summary>
    [JsonStringEnumMemberName("high_injury_risk_spike")]
    HighInjuryRiskSpike = 4,
}
