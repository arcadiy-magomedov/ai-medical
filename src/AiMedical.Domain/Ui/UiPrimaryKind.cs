using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Closed primary surface kinds supported by the declarative Mini App canvas (<c>SPEC-13</c> Sections 3–4).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<UiPrimaryKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<UiPrimaryKind>))]
public enum UiPrimaryKind
{
    /// <summary>
    /// Structured catalog-backed clinical or coaching intake form.
    /// </summary>
    [JsonStringEnumMemberName("intake_form")]
    IntakeForm = 0,

    /// <summary>
    /// Live workout session companion projected from an approved <c>TrainingRoutineProposalDto</c>.
    /// </summary>
    [JsonStringEnumMemberName("workout_session_tracker")]
    WorkoutSessionTracker = 1,

    /// <summary>
    /// Human-in-the-loop laboratory/document extraction review grid.
    /// </summary>
    [JsonStringEnumMemberName("editable_table")]
    EditableTable = 2,

    /// <summary>
    /// Interactive longitudinal biomarker or training progression chart explorer.
    /// </summary>
    [JsonStringEnumMemberName("timeseries_chart")]
    TimeSeriesChart = 3,

    /// <summary>
    /// Regimen or action-plan checklist tracker.
    /// </summary>
    [JsonStringEnumMemberName("checklist_tracker")]
    ChecklistTracker = 4,
}
