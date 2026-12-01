using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Safe user resolution actions permitted for a quarantined clinical document upload.
/// Note: An "Import Anyway" override into the active patient on a DateOfBirth conflict does not exist by construction (ADR-007).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<DocumentResolutionAction>))]
[JsonConverter(typeof(JsonStringEnumConverter<DocumentResolutionAction>))]
public enum DocumentResolutionAction
{
    /// <summary>
    /// Re-seals AEAD metadata and routes the quarantined upload into an existing household dependant's Topic.
    /// </summary>
    [JsonStringEnumMemberName("route_to_matching_dependant_topic")]
    RouteToMatchingDependantTopic = 0,

    /// <summary>
    /// Launches <c>/dependant add</c> to provision a dedicated Topic and route the upload there.
    /// </summary>
    [JsonStringEnumMemberName("create_new_dependant_profile")]
    CreateNewDependantProfile = 1,

    /// <summary>
    /// Confirms a name variant alias for the active patient (permitted ONLY when <c>ExtractedHeaderDateOfBirth == ActivePatientDateOfBirth</c>).
    /// </summary>
    [JsonStringEnumMemberName("confirm_alias_for_active_patient")]
    ConfirmAliasForActivePatient = 2,

    /// <summary>
    /// Confirms active-patient ownership when the document has no printed DateOfBirth header (<c>ExtractedHeaderDateOfBirth is null</c>).
    /// </summary>
    [JsonStringEnumMemberName("confirm_missing_header_for_active_patient")]
    ConfirmMissingHeaderForActivePatient = 3,

    /// <summary>
    /// Discards the staged record and immediately unlinks <c>blobs/{blob_id}.enc</c>.
    /// </summary>
    [JsonStringEnumMemberName("discard_upload")]
    DiscardUpload = 4,
}
