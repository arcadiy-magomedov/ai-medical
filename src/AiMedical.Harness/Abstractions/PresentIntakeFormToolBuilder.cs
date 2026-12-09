using AiMedical.Domain.Ui;
using Microsoft.Extensions.AI;

namespace AiMedical.Harness.Abstractions;

/// <summary>
/// Builds the closed, model-prose-free <c>present_intake_form</c> <see cref="AIFunction"/> tool (<c>SPEC-13</c> Sections 3 &amp; 4.1, <c>F1</c>, <c>F20</c>).
/// Models pass catalog <c>templateIds</c> only — zero freehand labels, options, dosages, or patient IDs exist on the tool schema.
/// </summary>
public static class PresentIntakeFormToolBuilder
{
    /// <summary>
    /// Canonical tool name exposed to clinical triage, specialist, and personal trainer roles.
    /// </summary>
    public const string ToolName = "present_intake_form";

    /// <summary>
    /// Creates a closure-pinned <c>present_intake_form</c> <see cref="AIFunction"/> enforcing catalog membership and max 1 call per turn.
    /// </summary>
    /// <param name="resolveContextAsync">Closure resolving server-verified <c>(Locale, IsPediatric, TodayUtc)</c>.</param>
    /// <param name="budget">Per-turn single-invocation budget.</param>
    /// <param name="bridge">Optional <see cref="IMiniAppIntakeBridge"/> handling session staging or synchronous resolution.</param>
    /// <param name="onSynchronousSubmission">Optional callback invoked when <paramref name="bridge"/> resolves a submission in-turn.</param>
    /// <returns>Closure-pinned <see cref="AIFunction"/>.</returns>
    public static AIFunction Create(
        Func<CancellationToken, Task<(string Locale, bool IsPediatric, DateOnly TodayUtc)>> resolveContextAsync,
        IntakeFormTurnBudget budget,
        IMiniAppIntakeBridge? bridge = null,
        Action<PatientIntakeSubmissionRecord>? onSynchronousSubmission = null)
    {
        ArgumentNullException.ThrowIfNull(resolveContextAsync);
        ArgumentNullException.ThrowIfNull(budget);

        return AIFunctionFactory.Create(
            (string[] templateIds, CancellationToken ct) =>
                ExecutePresentIntakeFormAsync(templateIds, resolveContextAsync, budget, bridge, onSynchronousSubmission, ct),
            name: ToolName,
            description:
                "Requests a structured multilingual patient intake Mini App form built strictly from server-owned IntakeQuestionCatalog template IDs " +
                "(symptom_onset, severity_scale, body_map, fever_check, pruritus_pain, recent_exposures_topicals, current_medications, training_schedule_equipment). " +
                "Maximum 1 call per turn; zero freehand text parameters.");
    }

    private static async Task<PresentIntakeFormToolResultDto> ExecutePresentIntakeFormAsync(
        string[]? templateIds,
        Func<CancellationToken, Task<(string Locale, bool IsPediatric, DateOnly TodayUtc)>> resolveContextAsync,
        IntakeFormTurnBudget budget,
        IMiniAppIntakeBridge? bridge,
        Action<PatientIntakeSubmissionRecord>? onSynchronousSubmission,
        CancellationToken ct)
    {
        if (!TryNormalizeAllowedTemplateIds(templateIds, out List<string> normalizedIds, out string? invalidToken))
        {
            return new PresentIntakeFormToolResultDto(
                Status: "rejected_invalid_template_id",
                ErrorCode: string.IsNullOrEmpty(invalidToken) ? "EMPTY_TEMPLATE_IDS" : $"UNKNOWN_TEMPLATE_ID:{invalidToken}",
                TemplateIds: [],
                FieldCount: 0,
                IncludesBodyMap: false,
                SubmissionProvenanceId: null);
        }

        if (!budget.TryClaimSingleTurnSlot())
        {
            return new PresentIntakeFormToolResultDto(
                Status: "rejected_max_one_per_turn",
                ErrorCode: "MAX_ONE_INTAKE_FORM_PER_TURN",
                TemplateIds: [],
                FieldCount: 0,
                IncludesBodyMap: false,
                SubmissionProvenanceId: null);
        }

        (string locale, bool isPediatric, DateOnly todayUtc) = await resolveContextAsync(ct).ConfigureAwait(false);
        UiSurfaceSpecDto surface = IntakeQuestionCatalog.BuildCollectSurface(normalizedIds, locale, isPediatric, todayUtc);
        var request = new IntakeFormRequestDto(normalizedIds, surface);

        PatientIntakeSubmissionRecord? syncSubmission = bridge is null
            ? null
            : await bridge.HandleIntakeFormRequestAsync(request, ct).ConfigureAwait(false);

        budget.RecordCapture(request, syncSubmission);
        if (syncSubmission is not null)
        {
            onSynchronousSubmission?.Invoke(syncSubmission);
        }

        return new PresentIntakeFormToolResultDto(
            Status: syncSubmission is not null ? "submitted" : "awaiting_submission",
            ErrorCode: null,
            TemplateIds: normalizedIds,
            FieldCount: surface.FormGroup?.Fields.Count ?? 0,
            IncludesBodyMap: surface.BodyMapSelector is not null,
            SubmissionProvenanceId: syncSubmission?.ProvenanceId);
    }

    private static bool TryNormalizeAllowedTemplateIds(
        string[]? rawIds,
        out List<string> distinctAllowed,
        out string? invalidToken)
    {
        distinctAllowed = [];
        invalidToken = null;
        if (rawIds is null || rawIds.Length == 0)
        {
            return false;
        }

        foreach (string? raw in rawIds)
        {
            string trimmed = raw?.Trim() ?? string.Empty;
            if (!IntakeQuestionCatalog.AllowedTemplateIds.Contains(trimmed))
            {
                invalidToken = raw ?? string.Empty;
                return false;
            }

            if (!distinctAllowed.Contains(trimmed, StringComparer.Ordinal))
            {
                distinctAllowed.Add(trimmed);
            }
        }

        return distinctAllowed.Count > 0;
    }
}
