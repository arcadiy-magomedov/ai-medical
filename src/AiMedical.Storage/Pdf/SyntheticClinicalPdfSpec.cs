using System.IO.Compression;

namespace AiMedical.Storage.Pdf;

/// <summary>
/// Specification for generating a deterministic, 100% synthetic clinical PDF document strictly in memory (<see cref="ReadOnlyMemory{T}"/>).
/// </summary>
/// <param name="LocaleTag">Target header locale (<c>cs-CZ</c>, <c>ru-RU</c>, or <c>en-US</c>).</param>
/// <param name="PatientFullName">Synthetic patient full name, or <see langword="null"/> to simulate a cropped headerless upload.</param>
/// <param name="PatientDateOfBirth">Synthetic patient DateOfBirth, or <see langword="null"/> when omitted or encoded only via synthetic birth number.</param>
/// <param name="SyntheticBirthNumber">Optional synthetic Czech birth number ending in <c>/0000</c> (for example, <c>850412/0000</c>).</param>
/// <param name="FacilityName">Optional synthetic laboratory name.</param>
/// <param name="SpecimenCollectedAtUtc">Optional specimen collection timestamp.</param>
/// <param name="LabRows">Laboratory rows to render into the PDF content stream.</param>
/// <param name="UseFlateCompression">When <see langword="true"/>, compresses the PDF content stream with <c>/Filter /FlateDecode</c> (<see cref="ZLibStream"/>).</param>
/// <param name="EncodeStringsAsUtf16Hex">When <see langword="true"/>, emits UTF-16BE <c>&lt;FEFF...&gt;</c> hex strings supporting full Czech &amp; Cyrillic scripts.</param>
public sealed record SyntheticClinicalPdfSpec(
    string LocaleTag,
    string? PatientFullName,
    DateOnly? PatientDateOfBirth,
    string? SyntheticBirthNumber,
    string? FacilityName,
    DateTimeOffset? SpecimenCollectedAtUtc,
    IReadOnlyList<SyntheticLabPdfRowSpec> LabRows,
    bool UseFlateCompression = true,
    bool EncodeStringsAsUtf16Hex = true);
