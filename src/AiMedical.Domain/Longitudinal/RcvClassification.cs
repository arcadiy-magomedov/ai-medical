namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Three-state assay-sensitivity classification for Reference Change Value (<c>RCV</c>) (<c>SPEC-10</c> H18).
/// </summary>
public enum RcvClassification
{
    /// <summary>
    /// Observed shift lies within expected within-subject biological + analytical variation.
    /// </summary>
    WithinExpectedVariation = 0,

    /// <summary>
    /// Exceeds RCV under optimistic $CV_{A,\min}$ but not conservative $CV_{A,\max}$.
    /// </summary>
    BorderlineAssayDependent = 1,

    /// <summary>
    /// Exceeds RCV even under conservative upper analytical imprecision $CV_{A,\max}$.
    /// </summary>
    ExceedsConservativeRcv = 2,

    /// <summary>
    /// Analytical imprecision $CV_A$ is undocumented for this analyte (never substituted with zero).
    /// </summary>
    AnalyticalPrecisionUnknown = 3,

    /// <summary>
    /// Consecutive points cross incompatible assay methods or discordant immunoassay reference ranges (<c>H19</c>).
    /// </summary>
    UnverifiedCrossAssayShift = 4,

    /// <summary>
    /// Fewer than two positive/uncensored comparable points.
    /// </summary>
    InsufficientPoints = 5,
}
