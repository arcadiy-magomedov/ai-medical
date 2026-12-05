namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Qualified Reference Change Value (<c>RCV</c>) evaluation with 3-state $[CV_{A,\min}, CV_{A,\max}]$ bounds and panel multiplicity gating (<c>SPEC-10</c> H18/M6).
/// </summary>
/// <param name="Classification">Assay-sensitivity classification.</param>
/// <param name="PassesPanelMultiplicityGate">Whether unsolicited multi-panel screening may surface this shift as an active drift alert ($99\%$ conservative RCV or 2-point confirmation).</param>
/// <param name="RelativeDeltaFraction">Signed relative shift $(x_2 - x_1) / x_1$.</param>
/// <param name="ConservativeRiseBound95">Positive 95% RCV threshold at $CV_{A,\max}$.</param>
/// <param name="ConservativeFallBound95">Negative 95% RCV threshold at $CV_{A,\max}$.</param>
/// <param name="OptimisticRiseBound95">Positive 95% RCV threshold at $CV_{A,\min}$.</param>
/// <param name="OptimisticFallBound95">Negative 95% RCV threshold at $CV_{A,\min}$.</param>
/// <param name="ConservativeRiseBound99">Positive 99% RCV threshold at $CV_{A,\max}$.</param>
/// <param name="ConservativeFallBound99">Negative 99% RCV threshold at $CV_{A,\max}$.</param>
/// <param name="UsedAsymmetricLogNormal">Whether asymmetric Fokkema-Fraser log-normal RCV was used ($CV_{\text{total}} &gt; 15\%$).</param>
/// <param name="QualificationNote">Clinical qualification text.</param>
public sealed record RcvEvaluationResult(
    RcvClassification Classification,
    bool PassesPanelMultiplicityGate,
    decimal? RelativeDeltaFraction,
    decimal? ConservativeRiseBound95,
    decimal? ConservativeFallBound95,
    decimal? OptimisticRiseBound95,
    decimal? OptimisticFallBound95,
    decimal? ConservativeRiseBound99,
    decimal? ConservativeFallBound99,
    bool UsedAsymmetricLogNormal,
    string QualificationNote);
