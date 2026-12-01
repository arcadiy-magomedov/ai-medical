namespace AiMedical.Domain.Primitives;

/// <summary>
/// Represents an exact, deterministically computed calendar and day-level chronological age at a specific observation date.
/// </summary>
/// <param name="Years">Completed calendar years since birth.</param>
/// <param name="Months">Remaining completed calendar months (<c>0..11</c>) beyond <paramref name="Years"/>.</param>
/// <param name="Days">Remaining calendar days (<c>0..30</c>) beyond <paramref name="Years"/> and <paramref name="Months"/>.</param>
/// <param name="TotalDays">Total elapsed calendar days since birth (<c>&gt;= 0</c>).</param>
/// <param name="Stratum">Deterministic age stratum derived from <paramref name="Years"/> and <paramref name="TotalDays"/>.</param>
public sealed record ExactClinicalAge(
    int Years,
    int Months,
    int Days,
    int TotalDays,
    PediatricStratum Stratum)
{
    /// <summary>
    /// Gets a value indicating whether the patient is in pediatric clinical mode (<c>Years &lt; 18</c>).
    /// </summary>
    public bool IsPediatric => Years < 18;

    /// <summary>
    /// Gets the binary <see cref="ClinicalMode"/> corresponding to <see cref="IsPediatric"/>.
    /// </summary>
    public ClinicalMode Mode => IsPediatric ? ClinicalMode.Pediatric : ClinicalMode.Adult;

    /// <summary>
    /// Computes an <see cref="ExactClinicalAge"/> deterministically from <paramref name="dateOfBirth"/> and <paramref name="observationDate"/>.
    /// </summary>
    /// <param name="dateOfBirth">The patient's verified calendar date of birth.</param>
    /// <param name="observationDate">The specimen collection, anthropometric measurement, or evaluation date.</param>
    /// <returns>The exact chronological age and pediatric/adult stratum on <paramref name="observationDate"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="observationDate"/> precedes <paramref name="dateOfBirth"/>.</exception>
    public static ExactClinicalAge FromBirthDate(DateOnly dateOfBirth, DateOnly observationDate)
    {
        if (observationDate < dateOfBirth)
        {
            throw new ArgumentOutOfRangeException(
                nameof(observationDate),
                observationDate,
                "Observation date cannot precede the patient's date of birth.");
        }

        int totalDays = observationDate.DayNumber - dateOfBirth.DayNumber;
        int totalMonths = ((observationDate.Year - dateOfBirth.Year) * 12) + (observationDate.Month - dateOfBirth.Month);
        if (totalMonths > 0 && dateOfBirth.AddMonths(totalMonths) > observationDate)
        {
            totalMonths--;
        }

        int years = totalMonths / 12;
        int months = totalMonths % 12;
        DateOnly monthAnchor = dateOfBirth.AddMonths(totalMonths);
        int days = observationDate.DayNumber - monthAnchor.DayNumber;

        PediatricStratum stratum = ResolveStratum(years, totalDays);
        return new ExactClinicalAge(years, months, days, totalDays, stratum);
    }

    /// <summary>
    /// Computes an <see cref="ExactClinicalAge"/> deterministically from <paramref name="dateOfBirth"/> and an explicit UTC timestamp.
    /// </summary>
    /// <param name="dateOfBirth">The patient's verified calendar date of birth.</param>
    /// <param name="observationTimestamp">The explicit timestamp whose UTC calendar date anchors the evaluation.</param>
    /// <returns>The exact chronological age on the UTC date of <paramref name="observationTimestamp"/>.</returns>
    public static ExactClinicalAge FromBirthDate(DateOnly dateOfBirth, DateTimeOffset observationTimestamp) =>
        FromBirthDate(dateOfBirth, DateOnly.FromDateTime(observationTimestamp.UtcDateTime));

    /// <summary>
    /// Resolves the <see cref="PediatricStratum"/> for a validated age in completed years and total days.
    /// </summary>
    /// <param name="years">Completed calendar years (<c>&gt;= 0</c>).</param>
    /// <param name="totalDays">Total elapsed days since birth (<c>&gt;= 0</c>).</param>
    /// <returns>The corresponding <see cref="PediatricStratum"/>.</returns>
    public static PediatricStratum ResolveStratum(int years, int totalDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(years);
        ArgumentOutOfRangeException.ThrowIfNegative(totalDays);

        if (totalDays <= 28)
        {
            return PediatricStratum.Neonate;
        }

        if (years < 1)
        {
            return PediatricStratum.Infant;
        }

        if (years < 12)
        {
            return PediatricStratum.Child;
        }

        if (years < 18)
        {
            return PediatricStratum.Adolescent;
        }

        return PediatricStratum.Adult;
    }
}
