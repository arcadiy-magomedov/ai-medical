namespace AiMedical.Domain.Training;

/// <summary>
/// Verbatim <c>specs/02</c> Section 3.1 contract for an ordered training day within <see cref="TrainingRoutineProposalDto"/>.
/// </summary>
/// <param name="DayOrder">1-based day index within the prescribed microcycle.</param>
/// <param name="DayTitleLocalized">Localized day title (for example, <c>Day 1 — Lower Body Hinge &amp; Core</c>).</param>
/// <param name="Exercises">Ordered prescribed exercises for this session.</param>
public sealed record PrescribedWorkoutDayDto(
    int DayOrder,
    string DayTitleLocalized,
    IReadOnlyList<PrescribedExerciseDto> Exercises);
