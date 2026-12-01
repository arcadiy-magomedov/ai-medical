using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Indicates patient fasting status at specimen collection time.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<FastingStatus>))]
[JsonConverter(typeof(JsonStringEnumConverter<FastingStatus>))]
public enum FastingStatus
{
    /// <summary>
    /// Verified fasting specimen.
    /// </summary>
    [JsonStringEnumMemberName("fasting")]
    Fasting = 0,

    /// <summary>
    /// Non-fasting / postprandial specimen.
    /// </summary>
    [JsonStringEnumMemberName("non_fasting")]
    NonFasting = 1,

    /// <summary>
    /// Fasting status not documented.
    /// </summary>
    [JsonStringEnumMemberName("unknown")]
    Unknown = 2,
}
