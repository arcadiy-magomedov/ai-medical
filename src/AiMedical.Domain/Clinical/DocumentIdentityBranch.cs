using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Enumerates the 5 deterministic outcome branches of the ADR-007 / ADR-010 PDF Name + Date-of-Birth identity guard.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<DocumentIdentityBranch>))]
[JsonConverter(typeof(JsonStringEnumConverter<DocumentIdentityBranch>))]
public enum DocumentIdentityBranch
{
    /// <summary>
    /// Branch 1: Extracted DateOfBirth matches active patient AND normalized name similarity <c>&gt;= 0.90</c> (or verified alias). Commits directly.
    /// </summary>
    [JsonStringEnumMemberName("verified_match")]
    VerifiedMatch = 0,

    /// <summary>
    /// Branch 2: Mismatches active patient and matches another household profile (<c>sibling_or_self_match</c>). Hard-blocks commit to active patient.
    /// </summary>
    [JsonStringEnumMemberName("sibling_or_self_match")]
    HouseholdMemberMismatch = 1,

    /// <summary>
    /// Branch 3: Extracted DateOfBirth is present, conflicts with active patient DateOfBirth, and matches no household profile (<c>dob_mismatch_unknown_person</c>). Hard-blocks commit to active patient.
    /// </summary>
    [JsonStringEnumMemberName("dob_mismatch_unknown_person")]
    UnknownPersonDobMismatch = 2,

    /// <summary>
    /// Branch 4: Extracted DateOfBirth matches active patient exactly, but normalized name similarity is below threshold (<c>name_variant_same_dob</c>). Quarantines pending alias confirmation.
    /// </summary>
    [JsonStringEnumMemberName("name_variant_same_dob")]
    SameDobUnrecognizedNameVariant = 3,

    /// <summary>
    /// Branch 5: Cropped image or document lacking both printed name and DateOfBirth (<c>missing_header_identity</c>). Quarantines pending explicit confirmation or routing.
    /// </summary>
    [JsonStringEnumMemberName("missing_header_identity")]
    MissingHeaderIdentity = 4,
}
