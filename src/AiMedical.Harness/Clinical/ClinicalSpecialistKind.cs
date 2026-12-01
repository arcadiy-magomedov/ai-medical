using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Harness.Clinical;

/// <summary>
/// Identifies selective MARC Stage 3 clinical domain specialists.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<ClinicalSpecialistKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<ClinicalSpecialistKind>))]
public enum ClinicalSpecialistKind
{
    /// <summary>
    /// Endocrinology &amp; Metabolic specialist (glycemic phenotyping, GCK/HNF1A-MODY vs T2D/T1D, lipids, thyroid).
    /// </summary>
    [JsonStringEnumMemberName("endocrinology_metabolic")]
    EndocrinologyMetabolic = 0,

    /// <summary>
    /// Gastroenterology, Hepatobiliary &amp; Clinical Nutrition specialist (celiac + total IgA, bile acid diarrhea, R-factor).
    /// </summary>
    [JsonStringEnumMemberName("gi_hepatobiliary_nutrition")]
    GastroenterologyHepatobiliaryNutrition = 1,

    /// <summary>
    /// Dermatology &amp; Trichology specialist (perioral dermatitis steroid-rebound, telogen effluvium, biotin assay warning).
    /// </summary>
    [JsonStringEnumMemberName("dermatology_trichology")]
    DermatologyTrichology = 2,

    /// <summary>
    /// Pediatrics specialist (automatically activated whenever <c>Age &lt; 18y</c>).
    /// </summary>
    [JsonStringEnumMemberName("pediatrics")]
    Pediatrics = 3,
}
