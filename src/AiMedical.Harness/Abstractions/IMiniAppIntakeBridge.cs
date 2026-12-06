using AiMedical.Domain.Ui;

namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Transport-agnostic port receiving validated catalog-backed <c>present_intake_form</c> requests (<c>SPEC-13</c> Sections 3, 5.1 &amp; 7.3).
/// </summary>
public interface IMiniAppIntakeBridge
{
    /// <summary>
    /// Handles a validated <see cref="IntakeFormRequestDto"/> captured during Stage 1 triage or coaching.
    /// Returns <see langword="null"/> when the session is durably parked for asynchronous Loop 2 resumption (<c>F5</c>),
    /// or a <see cref="PatientIntakeSubmissionRecord"/> when resolved synchronously in-turn.
    /// </summary>
    /// <param name="request">Validated catalog-backed intake form request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Optional synchronous <see cref="PatientIntakeSubmissionRecord"/>, or <see langword="null"/> when parked.</returns>
    Task<PatientIntakeSubmissionRecord?> HandleIntakeFormRequestAsync(
        IntakeFormRequestDto request,
        CancellationToken ct);
}
