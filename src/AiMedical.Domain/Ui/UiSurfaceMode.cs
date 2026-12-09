using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Distinguishes model-requested structured intake collection from deterministic safety-gated tracking surfaces (<c>SPEC-13</c> Section 3).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<UiSurfaceMode>))]
[JsonConverter(typeof(JsonStringEnumConverter<UiSurfaceMode>))]
public enum UiSurfaceMode
{
    /// <summary>
    /// Pre-synthesis structured symptom and history intake using closed server-owned templates.
    /// </summary>
    [JsonStringEnumMemberName("collect")]
    Collect = 0,

    /// <summary>
    /// Deterministic C# projection of safety-approved routines, staged extractions, charts, or checklists.
    /// </summary>
    [JsonStringEnumMemberName("display_and_track")]
    DisplayAndTrack = 1,
}
