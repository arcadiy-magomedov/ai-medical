using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Training;

/// <summary>
/// Canonical movement-pattern taxonomy enforced by <c>medical.db.workout_sets.movement_pattern</c> (ADR-010: always <c>hinge</c>, never <c>hip_hinge</c>).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<MovementPattern>))]
[JsonConverter(typeof(JsonStringEnumConverter<MovementPattern>))]
public enum MovementPattern
{
    /// <summary>
    /// Hip-dominant hinge pattern (deadlift, Romanian deadlift, good morning, hip thrust) — serialized strictly as <c>hinge</c>.
    /// </summary>
    [JsonStringEnumMemberName("hinge")]
    Hinge = 0,

    /// <summary>
    /// Bilateral knee-dominant squat pattern (<c>squat</c>).
    /// </summary>
    [JsonStringEnumMemberName("squat")]
    Squat = 1,

    /// <summary>
    /// Horizontal upper-body pushing pattern (<c>horizontal_push</c>).
    /// </summary>
    [JsonStringEnumMemberName("horizontal_push")]
    HorizontalPush = 2,

    /// <summary>
    /// Horizontal upper-body pulling / rowing pattern (<c>horizontal_pull</c>).
    /// </summary>
    [JsonStringEnumMemberName("horizontal_pull")]
    HorizontalPull = 3,

    /// <summary>
    /// Vertical overhead pushing pattern (<c>vertical_push</c>).
    /// </summary>
    [JsonStringEnumMemberName("vertical_push")]
    VerticalPush = 4,

    /// <summary>
    /// Vertical upper-body pulling pattern (<c>vertical_pull</c>).
    /// </summary>
    [JsonStringEnumMemberName("vertical_pull")]
    VerticalPull = 5,

    /// <summary>
    /// Unilateral / split-stance lower-body pattern (<c>lunge_single_leg</c>).
    /// </summary>
    [JsonStringEnumMemberName("lunge_single_leg")]
    LungeSingleLeg = 6,

    /// <summary>
    /// Loaded locomotion / carry pattern (<c>carry</c>).
    /// </summary>
    [JsonStringEnumMemberName("carry")]
    Carry = 7,

    /// <summary>
    /// Trunk anti-extension, anti-rotation, or flexion stabilization pattern (<c>core</c>).
    /// </summary>
    [JsonStringEnumMemberName("core")]
    Core = 8,

    /// <summary>
    /// Single-joint accessory isolation movement (<c>isolation</c>).
    /// </summary>
    [JsonStringEnumMemberName("isolation")]
    Isolation = 9,

    /// <summary>
    /// Cyclical aerobic or anaerobic conditioning (<c>cardio</c>).
    /// </summary>
    [JsonStringEnumMemberName("cardio")]
    Cardio = 10,

    /// <summary>
    /// Joint range-of-motion, stretching, or neuromuscular warmup work (<c>mobility</c>).
    /// </summary>
    [JsonStringEnumMemberName("mobility")]
    Mobility = 11,
}
