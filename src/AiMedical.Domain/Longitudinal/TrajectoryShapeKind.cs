namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Trajectory shape classification across chronological daily biomarker points (<c>SPEC-10</c> M5).
/// </summary>
public enum TrajectoryShapeKind
{
    /// <summary>
    /// Fewer than 2 elected daily points.
    /// </summary>
    InsufficientPoints = 0,

    /// <summary>
    /// Flat / narrow oscillation within biological noise.
    /// </summary>
    Stable = 1,

    /// <summary>
    /// Non-decreasing upward progression with net positive gain.
    /// </summary>
    MonotonicRise = 2,

    /// <summary>
    /// Non-increasing downward progression with net drop.
    /// </summary>
    MonotonicFall = 3,

    /// <summary>
    /// Transient rise to an interior peak followed by recovery toward baseline.
    /// </summary>
    HumpRecovery = 4,

    /// <summary>
    /// Transient dip to an interior trough followed by recovery toward baseline.
    /// </summary>
    DipRecovery = 5,

    /// <summary>
    /// Multi-directional reversals without single-peak recovery.
    /// </summary>
    Swing = 6,
}
