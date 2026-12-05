using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.Ui;

/// <summary>
/// Server-selected human body-map silhouette derived strictly from verified chronological age (<c>SPEC-13</c> <c>F13</c>).
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<BodySilhouetteKind>))]
[JsonConverter(typeof(JsonStringEnumConverter<BodySilhouetteKind>))]
public enum BodySilhouetteKind
{
    /// <summary>
    /// Neutral adult anterior/posterior silhouette (<c>Age &gt;= 18y</c> or unconfirmed).
    /// </summary>
    [JsonStringEnumMemberName("adult")]
    Adult = 0,

    /// <summary>
    /// Neutral pediatric anterior/posterior silhouette (<c>Age &lt; 18y</c>).
    /// </summary>
    [JsonStringEnumMemberName("pediatric")]
    Pediatric = 1,
}
