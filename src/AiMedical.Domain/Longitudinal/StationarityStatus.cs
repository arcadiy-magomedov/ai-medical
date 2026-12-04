namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Stationarity and clinical eligibility status for Empirical-Bayes homeostatic <c>Setpoint</c> and <c>prRI</c> (<c>SPEC-10</c> H21).
/// </summary>
public enum StationarityStatus
{
    /// <summary>
    /// Adult homeostatic series with steady-state uncensored points.
    /// </summary>
    EligibleStationary = 0,

    /// <summary>
    /// Excluded because patient is under 18 years of age (growth-driven developmental trajectory).
    /// </summary>
    PediatricDevelopmentalExcluded = 1,

    /// <summary>
    /// Excluded because analyte is not homeostatically stationary in the biological variation table.
    /// </summary>
    AnalyteNotHomeostatic = 2,

    /// <summary>
    /// Active post-treatment or dose-titration stabilization holdout window (<c>expected_therapeutic_transition</c>).
    /// </summary>
    PostTreatmentStabilizationHoldout = 3,

    /// <summary>
    /// Fewer than 2 steady-state uncensored points in the current comparable epoch.
    /// </summary>
    InsufficientPoints = 4,
}
