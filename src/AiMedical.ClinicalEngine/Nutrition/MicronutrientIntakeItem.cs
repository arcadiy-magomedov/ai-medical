namespace AiMedical.ClinicalEngine.Nutrition;

/// <summary>
/// Single supplemental or combined micronutrient daily intake item to evaluate against NIH ODS and EFSA Tolerable Upper Intake Levels (<c>UL</c>).
/// </summary>
/// <param name="NutrientCode">Nutrient identifier (<c>vitamin_a</c>, <c>vitamin_d</c>, <c>vitamin_b6</c>, <c>iron</c>, <c>zinc</c>, <c>selenium</c>, or <c>calcium</c>).</param>
/// <param name="DailyAmount">Total daily elemental/retinol/vitamin amount (<c>&gt;= 0</c>).</param>
/// <param name="Unit">Unit of <paramref name="DailyAmount"/> (<c>mg</c>, <c>ug</c>, <c>mcg</c>, or <c>IU</c>).</param>
/// <param name="IsPhysicianPrescribedTherapeuticRepletion">True when short-term therapeutic repletion (for example, prescribed oral iron for documented iron-deficiency anemia) was ordered by a physician.</param>
public sealed record MicronutrientIntakeItem(
    string NutrientCode,
    decimal DailyAmount,
    string Unit,
    bool IsPhysicianPrescribedTherapeuticRepletion = false);
