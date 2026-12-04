namespace AiMedical.Domain.Steward;

/// <summary>
/// Machine-validated clinical assertion tuple stored inside <c>Steward 2.0</c> (<c>SPEC-11</c> Part A.3, <c>H3</c>).
/// </summary>
/// <param name="SourceRid">Primary record citation handle (<c>obs:&lt;id&gt;</c>, <c>med:&lt;id&gt;</c>, <c>doc:&lt;id&gt;</c>).</param>
/// <param name="ConceptOrSeriesId">Canonical <c>series_id</c> or <c>concept_key</c>.</param>
/// <param name="OrganSystemOrCategory">Grouping category (e.g., <c>cardiovascular_lipids</c>, <c>medications</c>, <c>conditions</c>).</param>
/// <param name="AssertedValueText">Exact canonical or printed value string.</param>
/// <param name="AssertedUnitUcum">Canonical or printed UCUM unit.</param>
/// <param name="Comparator">Inequality comparator (<c>""</c> when exact).</param>
/// <param name="EventDateLocal">Local event/specimen date (<c>YYYY-MM-DD</c>).</param>
/// <param name="LifecycleStatus">Record status (<c>active</c>, <c>stopped</c>, <c>paused</c>, <c>final</c>).</param>
/// <param name="Polarity">Assertion polarity (<c>present</c>, <c>absent_negated</c>, <c>resolved</c>, <c>historical</c>).</param>
/// <param name="SummaryClause">Concise factual summary clause (causal diagnoses forbidden unless verbatim in clinician doc).</param>
public sealed record StewardFactTupleDto(
    string SourceRid,
    string ConceptOrSeriesId,
    string OrganSystemOrCategory,
    string AssertedValueText,
    string AssertedUnitUcum,
    string Comparator,
    DateOnly EventDateLocal,
    string LifecycleStatus,
    string Polarity,
    string SummaryClause);
