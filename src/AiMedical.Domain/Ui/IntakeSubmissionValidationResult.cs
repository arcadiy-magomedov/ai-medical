namespace AiMedical.Domain.Ui;

/// <summary>
/// Outcome of <see cref="IntakeSubmissionValidator.Validate"/>.
/// </summary>
/// <param name="IsValid">Whether all fields and body-map selections passed validation.</param>
/// <param name="ValidatedPayload">Canonical validated payload when <paramref name="IsValid"/> is <see langword="true"/>.</param>
/// <param name="ErrorCodes">Machine-readable validation failure codes.</param>
public sealed record IntakeSubmissionValidationResult(
    bool IsValid,
    ValidatedIntakePayloadDto? ValidatedPayload,
    IReadOnlyList<string> ErrorCodes);
