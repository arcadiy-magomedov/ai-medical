using AiMedical.Domain.Ui;

namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Thread-safe per-turn budget enforcing at most one <c>present_intake_form</c> invocation per turn and capturing
/// the resulting deterministic <see cref="IntakeFormRequestDto"/> (<c>SPEC-13</c> Sections 3 &amp; 5.1).
/// </summary>
public sealed class IntakeFormTurnBudget
{
    private readonly Lock _stateLock = new();
    private int _claimed;
    private IntakeFormRequestDto? _capturedRequest;
    private PatientIntakeSubmissionRecord? _synchronousSubmission;

    /// <summary>
    /// Gets the validated <see cref="IntakeFormRequestDto"/> captured during this turn, if any.
    /// </summary>
    public IntakeFormRequestDto? CapturedRequest
    {
        get
        {
            lock (_stateLock)
            {
                return _capturedRequest;
            }
        }
    }

    /// <summary>
    /// Gets the synchronous <see cref="PatientIntakeSubmissionRecord"/> returned in-turn by an <see cref="IMiniAppIntakeBridge"/>, if any.
    /// </summary>
    public PatientIntakeSubmissionRecord? SynchronousSubmission
    {
        get
        {
            lock (_stateLock)
            {
                return _synchronousSubmission;
            }
        }
    }

    /// <summary>
    /// Atomically claims the single per-turn <c>present_intake_form</c> slot.
    /// </summary>
    /// <returns><see langword="true"/> on the first valid invocation in the turn; otherwise <see langword="false"/>.</returns>
    public bool TryClaimSingleTurnSlot() =>
        Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;

    /// <summary>
    /// Stores the captured <see cref="IntakeFormRequestDto"/> and optional synchronous submission.
    /// </summary>
    /// <param name="request">Validated catalog-backed intake request.</param>
    /// <param name="synchronousSubmission">Optional immediately resolved intake submission.</param>
    public void RecordCapture(
        IntakeFormRequestDto request,
        PatientIntakeSubmissionRecord? synchronousSubmission = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_stateLock)
        {
            _capturedRequest = request;
            _synchronousSubmission = synchronousSubmission;
        }
    }
}
