using System.Text.Json.Serialization;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Closed declarative specification of a Mini App surface persisted in <c>ui_sessions.surface_spec_json</c>.
/// </summary>
/// <param name="Mode">Surface interaction mode (<c>collect</c> vs <c>display_and_track</c>).</param>
/// <param name="PrimaryKind">Primary UI block kind.</param>
/// <param name="TitleLocalized">Localized surface title.</param>
/// <param name="SubmitButtonLabelLocalized">Localized primary action button label.</param>
/// <param name="FormGroup">Optional catalog-backed intake form block.</param>
/// <param name="BodyMapSelector">Optional anatomical body-map selector block.</param>
/// <param name="WorkoutTracker">Optional live workout companion block.</param>
/// <param name="EditableTable">Optional HITL extraction table block.</param>
/// <param name="TimeSeriesChart">Optional longitudinal chart explorer block.</param>
/// <param name="ChecklistTracker">Optional regimen/action checklist block.</param>
public sealed record UiSurfaceSpecDto(
    [property: JsonPropertyName("mode")] UiSurfaceMode Mode,
    [property: JsonPropertyName("primaryKind")] UiPrimaryKind PrimaryKind,
    [property: JsonPropertyName("titleLocalized")] string TitleLocalized,
    [property: JsonPropertyName("submitButtonLabelLocalized")] string SubmitButtonLabelLocalized,
    [property: JsonPropertyName("formGroup")] FormGroupBlockDto? FormGroup = null,
    [property: JsonPropertyName("bodyMapSelector")] BodyMapSelectorBlockDto? BodyMapSelector = null,
    [property: JsonPropertyName("workoutTracker")] WorkoutSessionTrackerBlockDto? WorkoutTracker = null,
    [property: JsonPropertyName("editableTable")] EditableTableBlockDto? EditableTable = null,
    [property: JsonPropertyName("timeSeriesChart")] TimeSeriesChartBlockDto? TimeSeriesChart = null,
    [property: JsonPropertyName("checklistTracker")] ChecklistTrackerBlockDto? ChecklistTracker = null);
