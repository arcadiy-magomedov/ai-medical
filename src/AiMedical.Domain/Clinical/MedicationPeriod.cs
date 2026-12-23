using System.Runtime.InteropServices;

namespace AiMedical.Domain.Clinical;

/// <summary>Exact regimen boundaries shared by medication history, plan projections and the clinical passport.</summary>
/// <param name="StartUtc">First instant of treatment.</param>
/// <param name="StopUtc">First instant off treatment.</param>
/// <param name="WashoutUntilUtc">First instant after residual effects are expected to clear.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct MedicationPeriod(DateTimeOffset StartUtc, DateTimeOffset? StopUtc, DateTimeOffset? WashoutUntilUtc)
{
    /// <summary>Distinguishes active treatment from possible residual assay interference.</summary>
    /// <param name="asOfUtc">Reference instant.</param>
    /// <returns>The status and the next instant at which it changes.</returns>
    public (string Status, DateTimeOffset? NextChangeUtc) At(DateTimeOffset asOfUtc)
    {
        if (asOfUtc < StartUtc)
        {
            return ("scheduled", StartUtc);
        }

        if (StopUtc is null || asOfUtc < StopUtc)
        {
            return ("active", StopUtc);
        }

        return asOfUtc < WashoutUntilUtc ? ("washout", WashoutUntilUtc) : ("stopped", null);
    }
}
