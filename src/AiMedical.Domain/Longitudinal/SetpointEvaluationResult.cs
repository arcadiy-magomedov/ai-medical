namespace AiMedical.Domain.Longitudinal;

/// <summary>
/// Estimator-consistent Empirical-Bayes homeostatic <c>Setpoint</c> ($m_n$) and 95% predictive personalized reference interval (<c>prRI</c>) (<c>SPEC-10</c> H20/H21).
/// </summary>
/// <param name="Status">Stationarity gate outcome.</param>
/// <param name="SteadyStatePointCount">Count of uncensored steady-state points in the comparable epoch.</param>
/// <param name="DistributionScale"><c>"normal"</c> or <c>"lognormal"</c>.</param>
/// <param name="PosteriorSetpoint">Personal setpoint center in canonical units.</param>
/// <param name="PrRiLow95">Lower 95% predictive personal reference limit.</param>
/// <param name="PrRiHigh95">Upper 95% predictive personal reference limit.</param>
/// <param name="ShrinkageWeight">Empirical-Bayes weight $w_n \in [0, 1]$ placed on the patient's own observations.</param>
/// <param name="WorkingScaleVarianceS2">Single-measurement total within-person variance $s^2 = \sigma_I^2 + \sigma_A^2$ on the working scale.</param>
/// <param name="WorkingScalePosteriorVarianceVn">Posterior setpoint uncertainty $v_n$ on the working scale.</param>
/// <param name="CanonicalUnitUcum">Canonical UCUM unit.</param>
/// <param name="QualificationNote">Human-readable clinical qualification or holdout reason.</param>
public sealed record SetpointEvaluationResult(
    StationarityStatus Status,
    int SteadyStatePointCount,
    string DistributionScale,
    decimal? PosteriorSetpoint,
    decimal? PrRiLow95,
    decimal? PrRiHigh95,
    decimal? ShrinkageWeight,
    decimal? WorkingScaleVarianceS2,
    decimal? WorkingScalePosteriorVarianceVn,
    string CanonicalUnitUcum,
    string QualificationNote);
