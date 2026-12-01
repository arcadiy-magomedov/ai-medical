using AiMedical.Domain.Training;

namespace AiMedical.Domain.Ports;

/// <summary>
/// Complete localized specification for rendering a Personal Trainer <c>/trainer progress</c> chart strictly as an in-memory PNG.
/// </summary>
/// <param name="ExerciseCode">Canonical exercise slug (or <c>summary</c> for multi-panel weekly overview).</param>
/// <param name="MovementPattern">Optional canonical <see cref="Training.MovementPattern"/>.</param>
/// <param name="TitleLocalized">Localized chart title.</param>
/// <param name="SubtitleLocalized">Localized context subtitle.</param>
/// <param name="XAxisLabelLocalized">Localized calendar X-axis label.</param>
/// <param name="TonnageYAxisLabelLocalized">Localized tonnage Y-axis label (<c>kg</c>).</param>
/// <param name="StrengthYAxisLabelLocalized">Optional localized <c>e1RM</c> / top-set Y-axis label (<c>kg</c>).</param>
/// <param name="LocaleTag">BCP-47 locale tag governing Latin/Cyrillic typography.</param>
/// <param name="SuppressOneRepMaxCurve">True when <c>Age &lt; 18</c> or high-rep endurance sets suppress <c>1RM</c> curves (ADR-010).</param>
/// <param name="Points">Chronological training progression data points.</param>
/// <param name="WidthPixels">Target pixel width (defaults to <c>1200</c>).</param>
/// <param name="HeightPixels">Target pixel height (defaults to <c>720</c>).</param>
public sealed record TrainingProgressionChartSpecDto(
    string ExerciseCode,
    MovementPattern? MovementPattern,
    string TitleLocalized,
    string SubtitleLocalized,
    string XAxisLabelLocalized,
    string TonnageYAxisLabelLocalized,
    string? StrengthYAxisLabelLocalized,
    string LocaleTag,
    bool SuppressOneRepMaxCurve,
    IReadOnlyList<TrainingProgressionPointDto> Points,
    int WidthPixels = 1200,
    int HeightPixels = 720);
