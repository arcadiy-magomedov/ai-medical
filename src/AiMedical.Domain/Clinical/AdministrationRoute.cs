using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Identifies the anatomical route of administration for a medication or supplement regimen.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<AdministrationRoute>))]
[JsonConverter(typeof(JsonStringEnumConverter<AdministrationRoute>))]
public enum AdministrationRoute
{
    /// <summary>
    /// Oral administration.
    /// </summary>
    [JsonStringEnumMemberName("oral")]
    Oral = 0,

    /// <summary>
    /// Sublingual administration.
    /// </summary>
    [JsonStringEnumMemberName("sublingual")]
    Sublingual = 1,

    /// <summary>
    /// Cutaneous / topical administration.
    /// </summary>
    [JsonStringEnumMemberName("topical")]
    Topical = 2,

    /// <summary>
    /// Inhaled respiratory administration.
    /// </summary>
    [JsonStringEnumMemberName("inhaled")]
    Inhaled = 3,

    /// <summary>
    /// Intranasal administration.
    /// </summary>
    [JsonStringEnumMemberName("nasal")]
    Nasal = 4,

    /// <summary>
    /// Ophthalmic administration.
    /// </summary>
    [JsonStringEnumMemberName("ophthalmic")]
    Ophthalmic = 5,

    /// <summary>
    /// Otic administration.
    /// </summary>
    [JsonStringEnumMemberName("otic")]
    Otic = 6,

    /// <summary>
    /// Rectal administration.
    /// </summary>
    [JsonStringEnumMemberName("rectal")]
    Rectal = 7,

    /// <summary>
    /// Subcutaneous injection.
    /// </summary>
    [JsonStringEnumMemberName("subcutaneous")]
    Subcutaneous = 8,

    /// <summary>
    /// Intramuscular injection.
    /// </summary>
    [JsonStringEnumMemberName("intramuscular")]
    Intramuscular = 9,

    /// <summary>
    /// Intravenous infusion or bolus.
    /// </summary>
    [JsonStringEnumMemberName("intravenous")]
    Intravenous = 10,

    /// <summary>
    /// Transdermal patch or gel.
    /// </summary>
    [JsonStringEnumMemberName("transdermal")]
    Transdermal = 11,

    /// <summary>
    /// Other administration route.
    /// </summary>
    [JsonStringEnumMemberName("other")]
    Other = 12,
}
