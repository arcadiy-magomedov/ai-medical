namespace AiMedical.Domain.Primitives;

/// <summary>
/// Represents the deterministic outcome of a clinical or training calculation, carrying provenance and primary formula citation metadata.
/// </summary>
/// <typeparam name="T">The type of the computed result value.</typeparam>
/// <param name="IsSuccess">Indicates whether the calculation succeeded within all clinical and domain preconditions.</param>
/// <param name="Value">The computed value when <paramref name="IsSuccess"/> is <see langword="true"/>; otherwise, the default value of <typeparamref name="T"/>.</param>
/// <param name="ErrorCode">Machine-readable guard or validation code when <paramref name="IsSuccess"/> is <see langword="false"/>.</param>
/// <param name="ErrorMessage">Human-readable explanation of why the calculation could not be evaluated when <paramref name="IsSuccess"/> is <see langword="false"/>.</param>
/// <param name="CalculationProvenanceId">Deterministic provenance identifier (typically lowercase 36-character UUIDv7) bound by downstream clinical or trainer claims.</param>
/// <param name="FormulaCitation">Authoritative primary-literature citation for the evaluated clinical or exercise-science equation.</param>
public sealed record CalculationOutcome<T>(
    bool IsSuccess,
    T? Value,
    string? ErrorCode,
    string? ErrorMessage,
    string CalculationProvenanceId,
    string FormulaCitation);

/// <summary>
/// Provides factory helpers for constructing <see cref="CalculationOutcome{T}"/> instances.
/// </summary>
public static class CalculationOutcome
{
    /// <summary>
    /// Creates a successful <see cref="CalculationOutcome{T}"/> with required provenance and literature citation metadata.
    /// </summary>
    /// <typeparam name="T">The computed result value type.</typeparam>
    /// <param name="value">The computed value.</param>
    /// <param name="calculationProvenanceId">The non-empty provenance identifier.</param>
    /// <param name="formulaCitation">The non-empty primary-literature citation.</param>
    /// <returns>A successful <see cref="CalculationOutcome{T}"/>.</returns>
    public static CalculationOutcome<T> Success<T>(
        T value,
        string calculationProvenanceId,
        string formulaCitation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calculationProvenanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(formulaCitation);

        return new CalculationOutcome<T>(
            IsSuccess: true,
            Value: value,
            ErrorCode: null,
            ErrorMessage: null,
            CalculationProvenanceId: calculationProvenanceId,
            FormulaCitation: formulaCitation);
    }

    /// <summary>
    /// Creates a failed/guarded <see cref="CalculationOutcome{T}"/> describing why an equation was not evaluated.
    /// </summary>
    /// <typeparam name="T">The expected result value type.</typeparam>
    /// <param name="errorCode">The non-empty machine-readable guard code.</param>
    /// <param name="errorMessage">The non-empty explanation message.</param>
    /// <param name="calculationProvenanceId">The non-empty provenance identifier.</param>
    /// <param name="formulaCitation">The non-empty primary-literature citation.</param>
    /// <returns>A failed <see cref="CalculationOutcome{T}"/>.</returns>
    public static CalculationOutcome<T> Failure<T>(
        string errorCode,
        string errorMessage,
        string calculationProvenanceId,
        string formulaCitation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);
        ArgumentException.ThrowIfNullOrWhiteSpace(calculationProvenanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(formulaCitation);

        return new CalculationOutcome<T>(
            IsSuccess: false,
            Value: default,
            ErrorCode: errorCode,
            ErrorMessage: errorMessage,
            CalculationProvenanceId: calculationProvenanceId,
            FormulaCitation: formulaCitation);
    }
}
