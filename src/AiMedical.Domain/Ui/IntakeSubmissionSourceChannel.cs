using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Records which channel won atomic intake resolution (<c>SPEC-13</c> Sections 5.2 &amp; 6).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<IntakeSubmissionSourceChannel>))]
[JsonConverter(typeof(JsonStringEnumConverter<IntakeSubmissionSourceChannel>))]
public enum IntakeSubmissionSourceChannel
{
    /// <summary>
    /// Submitted through the authenticated E2EE Mini App form.
    /// </summary>
    [JsonStringEnumMemberName("mini_app_form")]
    MiniAppForm = 0,

    /// <summary>
    /// Answered in natural-language Telegram chat superseding the pending form.
    /// </summary>
    [JsonStringEnumMemberName("chat_fallback")]
    ChatFallback = 1,
}
