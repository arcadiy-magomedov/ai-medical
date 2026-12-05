using System.Globalization;
using AiMedical.Domain.Clinical;
using AiMedical.Domain.Ingestion;
using AiMedical.Domain.Ui;
using AiMedical.Harness.Ingestion;
using AiMedical.Harness.Localization;

namespace AiMedical.Bot.Host.MiniApp.Projectors;

/// <summary>
/// 100% deterministic C# projector building <see cref="UiSurfaceSpecDto"/> (<c>editable_table</c>)
/// from staged HITL extraction drafts after verifying absence of hard-DOB quarantine (<c>SPEC-13</c> Sections 3 &amp; 5.4, <c>F14</c>).
/// </summary>
internal static class HitlTableUiSurfaceProjector
{
    /// <summary>
    /// Projects a staged extraction draft into an <see cref="EditableTableBlockDto"/> surface, returning <see langword="null"/>
    /// if the patient has an active hard-DOB document quarantine or the draft is not awaiting confirmation.
    /// </summary>
    public static UiSurfaceSpecDto? TryProjectStagedDraft(
        StagedExtractionDraftRecord draft,
        PatientProfile patient,
        int expectedRevision,
        bool hasHardDobQuarantine,
        string locale)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(patient);

        if (hasHardDobQuarantine
            || !string.Equals(draft.Status, "awaiting_user_confirmation", StringComparison.Ordinal)
            || draft.TableReadings.Count == 0)
        {
            return null;
        }

        string normLocale = LanguageMirroringService.NormalizeLocale(locale);
        IReadOnlyList<TableExtractedReadingDraft> scrubbed = ClinicalProseFactGate.ScrubVisionTableReadings(draft.TableReadings, patient);
        if (scrubbed.Count == 0)
        {
            return null;
        }

        List<EditableTableRowDto> rows = new(scrubbed.Count);
        for (int idx = 0; idx < scrubbed.Count; idx++)
        {
            TableExtractedReadingDraft r = scrubbed[idx];
            rows.Add(new EditableTableRowDto(
                RowIndex: idx,
                Included: true,
                NameText: r.NameText,
                ValueText: r.ValueText,
                UnitText: r.UnitText,
                RefRangeText: r.RefRangeText,
                PrintedFlagText: r.PrintedFlagText,
                LocalDateIso: r.RowDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        string title = LocalizeTableTitle(normLocale);
        var tableBlock = new EditableTableBlockDto(
            BlockId: "hitl_extraction_grid",
            ExtractionId: draft.ExtractionId,
            ExpectedRevision: Math.Max(1, expectedRevision),
            TitleLocalized: title,
            Rows: rows);

        return new UiSurfaceSpecDto(
            Mode: UiSurfaceMode.DisplayAndTrack,
            PrimaryKind: UiPrimaryKind.EditableTable,
            TitleLocalized: title,
            SubmitButtonLabelLocalized: LocalizeConfirmLabel(normLocale),
            EditableTable: tableBlock);
    }

    private static string LocalizeTableTitle(string locale) =>
        locale switch
        {
            LanguageMirroringService.RussianLocale => "Проверка распознанных лабораторных показателей",
            LanguageMirroringService.CzechLocale => "Kontrola rozpoznaných laboratorních hodnot",
            _ => "Review Extracted Laboratory Values",
        };

    private static string LocalizeConfirmLabel(string locale) =>
        locale switch
        {
            LanguageMirroringService.RussianLocale => "Подтвердить и сохранить",
            LanguageMirroringService.CzechLocale => "Potvrdit a uložit",
            _ => "Confirm & Save",
        };
}
