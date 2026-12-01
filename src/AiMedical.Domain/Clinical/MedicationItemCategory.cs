using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Classifies a medication, supplement, or biologic regimen entry.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<MedicationItemCategory>))]
[JsonConverter(typeof(JsonStringEnumConverter<MedicationItemCategory>))]
public enum MedicationItemCategory
{
    /// <summary>
    /// Prescription pharmaceutical medication.
    /// </summary>
    [JsonStringEnumMemberName("prescription_medication")]
    PrescriptionMedication = 0,

    /// <summary>
    /// Over-the-counter medication.
    /// </summary>
    [JsonStringEnumMemberName("otc_medication")]
    OtcMedication = 1,

    /// <summary>
    /// Dietary vitamin, mineral, or ergogenic supplement (for example, biotin or creatine).
    /// </summary>
    [JsonStringEnumMemberName("supplement")]
    Supplement = 2,

    /// <summary>
    /// Herbal or botanical preparation.
    /// </summary>
    [JsonStringEnumMemberName("herbal")]
    Herbal = 3,

    /// <summary>
    /// Biologic therapy or vaccine.
    /// </summary>
    [JsonStringEnumMemberName("biologic_or_vaccine")]
    BiologicOrVaccine = 4,
}
