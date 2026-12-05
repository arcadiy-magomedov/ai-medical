using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Durable lifecycle state of a <c>medical.db.ui_sessions</c> row (<c>SPEC-13</c> Section 6).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<UiSessionStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<UiSessionStatus>))]
public enum UiSessionStatus
{
    /// <summary>
    /// Waiting for single-winner intake resolution via Mini App submit or chat fallback.
    /// </summary>
    [JsonStringEnumMemberName("awaiting_submission")]
    AwaitingSubmission = 0,

    /// <summary>
    /// Open interactive tracking surface accepting contiguous client events.
    /// </summary>
    [JsonStringEnumMemberName("active")]
    Active = 1,

    /// <summary>
    /// Locked in a pain or exertional red-flag safety hold (<c>pain &gt;= 4/10</c> or acute warning symptom).
    /// </summary>
    [JsonStringEnumMemberName("safety_held")]
    SafetyHeld = 2,

    /// <summary>
    /// Completed normally (for example, intake submitted or table confirmed).
    /// </summary>
    [JsonStringEnumMemberName("completed")]
    Completed = 3,

    /// <summary>
    /// Superseded atomically by a natural-language chat reply in the originating topic.
    /// </summary>
    [JsonStringEnumMemberName("superseded_by_chat")]
    SupersededByChat = 4,

    /// <summary>
    /// Cancelled by explicit user <c>Stop</c> or <c>/cancel</c>.
    /// </summary>
    [JsonStringEnumMemberName("cancelled")]
    Cancelled = 5,

    /// <summary>
    /// Expired after reaching <c>expires_at_utc</c>.
    /// </summary>
    [JsonStringEnumMemberName("expired")]
    Expired = 6,

    /// <summary>
    /// Terminated due to account or bot credential revocation.
    /// </summary>
    [JsonStringEnumMemberName("revoked")]
    Revoked = 7,
}
