using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Clinical;
using AiMedical.Harness.Localization;

namespace AiMedical.Bot.Host.MiniApp.Projectors;

/// <summary>
/// 100% deterministic C# projector building <see cref="UiSurfaceSpecDto"/> (<c>checklist_tracker</c>)
/// strictly from entailment-approved <c>ActionPlan</c> claims or active <see cref="MedicationRegimenRecord"/> rows (<c>SPEC-13</c> Section 3).
/// </summary>
internal static class ChecklistUiSurfaceProjector
{
    /// <summary>
    /// Projects entailment-approved <c>ActionPlan</c> claims into a checkable patient action list.
    /// Returns <see langword="null"/> if <see cref="EntailmentVerdictDto.IsApproved"/> is <see langword="false"/>, fallback was used, or emergency fired.
    /// </summary>
    public static UiSurfaceSpecDto? TryProjectApprovedActionPlan(ClinicalTurnResultDto turnResult)
    {
        ArgumentNullException.ThrowIfNull(turnResult);
        if (!turnResult.FinalVerdict.IsApproved
            || turnResult.UsedDeterministicSafeFallback
            || turnResult.RedFlags.IsEmergencyTriggered)
        {
            return null;
        }

        List<ChecklistItemDto> items = turnResult.Advice.Claims
            .Where(static c => c.Section == ClinicalAdviceSection.ActionPlan)
            .Select(static c => new ChecklistItemDto(
                ItemId: UuidV7.FormatCanonical(c.ClaimId),
                LabelLocalized: c.Statement,
                SubtitleLocalized: null,
                Completed: false))
            .ToList();

        if (items.Count == 0)
        {
            return null;
        }

        string locale = LanguageMirroringService.NormalizeLocale(turnResult.Advice.DetectedLocale);
        string title = LocalizeChecklistTitle(locale);
        return new UiSurfaceSpecDto(
            Mode: UiSurfaceMode.DisplayAndTrack,
            PrimaryKind: UiPrimaryKind.ChecklistTracker,
            TitleLocalized: title,
            SubmitButtonLabelLocalized: LocalizeSaveLabel(locale),
            ChecklistTracker: new ChecklistTrackerBlockDto("action_plan_checklist", title, items));
    }

    /// <summary>
    /// Projects active <see cref="MedicationRegimenRecord"/> items into a daily regimen checklist.
    /// </summary>
    public static UiSurfaceSpecDto? TryProjectActiveMedications(
        IReadOnlyList<MedicationRegimenRecord> regimens,
        string locale)
    {
        ArgumentNullException.ThrowIfNull(regimens);
        if (regimens.Count == 0)
        {
            return null;
        }

        string normLocale = LanguageMirroringService.NormalizeLocale(locale);
        List<ChecklistItemDto> items = regimens
            .Select(MapMedicationChecklistItem)
            .ToList();

        string title = LocalizeChecklistTitle(normLocale);
        return new UiSurfaceSpecDto(
            Mode: UiSurfaceMode.DisplayAndTrack,
            PrimaryKind: UiPrimaryKind.ChecklistTracker,
            TitleLocalized: title,
            SubmitButtonLabelLocalized: LocalizeSaveLabel(normLocale),
            ChecklistTracker: new ChecklistTrackerBlockDto("medication_regimen_checklist", title, items));
    }

    private static ChecklistItemDto MapMedicationChecklistItem(MedicationRegimenRecord m)
    {
        string dose = m.SingleDoseAmount.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{m.SingleDoseAmount.Value} {m.DoseUnit?.Value}").Trim()
            : string.Empty;
        string subtitle = string.Join(
            " - ",
            new[] { dose, m.ScheduleCode ?? m.ScheduleNotesRaw }.Where(static s => !string.IsNullOrWhiteSpace(s)));
        return new ChecklistItemDto(
            ItemId: UuidV7.FormatCanonical(m.RegimenId),
            LabelLocalized: m.CanonicalNameEn ?? m.RawDisplayName,
            SubtitleLocalized: string.IsNullOrWhiteSpace(subtitle) ? null : subtitle,
            Completed: false);
    }

    private static string LocalizeChecklistTitle(string locale) =>
        locale switch
        {
            LanguageMirroringService.RussianLocale => "План действий и приёма",
            LanguageMirroringService.CzechLocale => "Akční plán a režim",
            _ => "Action & Regimen Checklist",
        };

    private static string LocalizeSaveLabel(string locale) =>
        locale switch
        {
            LanguageMirroringService.RussianLocale => "Сохранить отметки",
            LanguageMirroringService.CzechLocale => "Uložit postup",
            _ => "Save Progress",
        };
}
