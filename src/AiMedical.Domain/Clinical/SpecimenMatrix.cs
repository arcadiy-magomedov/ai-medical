using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Identifies the biological specimen matrix of a laboratory observation.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SpecimenMatrix>))]
[JsonConverter(typeof(JsonStringEnumConverter<SpecimenMatrix>))]
public enum SpecimenMatrix
{
    /// <summary>
    /// Serum or plasma specimen.
    /// </summary>
    [JsonStringEnumMemberName("serum_or_plasma")]
    SerumOrPlasma = 0,

    /// <summary>
    /// Whole blood specimen.
    /// </summary>
    [JsonStringEnumMemberName("whole_blood")]
    WholeBlood = 1,

    /// <summary>
    /// Venous blood specimen.
    /// </summary>
    [JsonStringEnumMemberName("venous_blood")]
    VenousBlood = 2,

    /// <summary>
    /// Capillary blood specimen.
    /// </summary>
    [JsonStringEnumMemberName("capillary_blood")]
    CapillaryBlood = 3,

    /// <summary>
    /// Spot urine specimen.
    /// </summary>
    [JsonStringEnumMemberName("urine_spot")]
    UrineSpot = 4,

    /// <summary>
    /// Timed 24-hour urine collection.
    /// </summary>
    [JsonStringEnumMemberName("urine_24h")]
    Urine24Hour = 5,

    /// <summary>
    /// Stool specimen.
    /// </summary>
    [JsonStringEnumMemberName("stool")]
    Stool = 6,

    /// <summary>
    /// Saliva specimen.
    /// </summary>
    [JsonStringEnumMemberName("saliva")]
    Saliva = 7,

    /// <summary>
    /// Cerebrospinal fluid specimen.
    /// </summary>
    [JsonStringEnumMemberName("csf")]
    CerebrospinalFluid = 8,

    /// <summary>
    /// Mucosal or lesion swab specimen.
    /// </summary>
    [JsonStringEnumMemberName("swab")]
    Swab = 9,

    /// <summary>
    /// Other specimen matrix.
    /// </summary>
    [JsonStringEnumMemberName("other")]
    Other = 10,
}
