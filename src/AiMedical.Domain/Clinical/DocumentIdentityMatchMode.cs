using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Records how a verified clinical document matched its bound patient profile.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<DocumentIdentityMatchMode>))]
[JsonConverter(typeof(JsonStringEnumConverter<DocumentIdentityMatchMode>))]
public enum DocumentIdentityMatchMode
{
    /// <summary>
    /// Exact DateOfBirth and high-confidence name match.
    /// </summary>
    [JsonStringEnumMemberName("exact_match")]
    ExactMatch = 0,

    /// <summary>
    /// Exact DateOfBirth and normalized diacritic/transliteration match.
    /// </summary>
    [JsonStringEnumMemberName("normalized_script_match")]
    NormalizedScriptMatch = 1,

    /// <summary>
    /// Rerouted from another household topic to an exact matching dependant profile.
    /// </summary>
    [JsonStringEnumMemberName("rerouted_exact_match")]
    ReroutedExactMatch = 2,

    /// <summary>
    /// User confirmed a name alias when DateOfBirth matched exactly.
    /// </summary>
    [JsonStringEnumMemberName("user_confirmed_name_alias")]
    UserConfirmedNameAlias = 3,

    /// <summary>
    /// User confirmed patient ownership on a cropped document with no printed header identity.
    /// </summary>
    [JsonStringEnumMemberName("user_confirmed_missing_header")]
    UserConfirmedMissingHeader = 4,
}
