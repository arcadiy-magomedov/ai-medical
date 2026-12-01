using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Clinical;

/// <summary>
/// Identifies the analytical assay methodology when documented on a laboratory report.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<AssayMethodology>))]
[JsonConverter(typeof(JsonStringEnumConverter<AssayMethodology>))]
public enum AssayMethodology
{
    /// <summary>
    /// Immunoassay (susceptible to streptavidin-biotin interference when applicable).
    /// </summary>
    [JsonStringEnumMemberName("immunoassay")]
    Immunoassay = 0,

    /// <summary>
    /// Liquid chromatography–tandem mass spectrometry.
    /// </summary>
    [JsonStringEnumMemberName("lc_ms_ms")]
    LcMsMs = 1,

    /// <summary>
    /// Enzymatic colorimetric or kinetic assay.
    /// </summary>
    [JsonStringEnumMemberName("enzymatic")]
    Enzymatic = 2,

    /// <summary>
    /// Alkaline picrate Jaffe creatinine method.
    /// </summary>
    [JsonStringEnumMemberName("jaffe_creatinine")]
    JaffeCreatinine = 3,

    /// <summary>
    /// Ion-selective electrode potentiometry.
    /// </summary>
    [JsonStringEnumMemberName("ion_selective_electrode")]
    IonSelectiveElectrode = 4,

    /// <summary>
    /// Automated flow cytometry.
    /// </summary>
    [JsonStringEnumMemberName("flow_cytometry")]
    FlowCytometry = 5,

    /// <summary>
    /// Polymerase chain reaction / nucleic acid amplification test.
    /// </summary>
    [JsonStringEnumMemberName("pcr_naat")]
    PcrNaat = 6,

    /// <summary>
    /// Other analytical methodology.
    /// </summary>
    [JsonStringEnumMemberName("other")]
    Other = 7,
}
