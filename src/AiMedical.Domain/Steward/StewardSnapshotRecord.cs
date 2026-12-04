namespace AiMedical.Domain.Steward;

/// <summary>
/// Persisted <c>Steward 2.0</c> snapshot row in <c>medical.db.patient_clinical_state_snapshots</c> (<c>SPEC-11</c> Part A).
/// </summary>
/// <param name="SnapshotId">Canonical UUIDv7 snapshot identifier.</param>
/// <param name="PatientId">Owning patient UUIDv7 identifier.</param>
/// <param name="VersionNumber">Monotonic snapshot version.</param>
/// <param name="SourceRevision">Patient <c>vault_mutation_seq</c> captured at build start (<c>H10</c>).</param>
/// <param name="SourceWatermarkSha256">64-char SHA-256 digest of input records.</param>
/// <param name="EngineBundleVersion">Terminology/calculator bundle version.</param>
/// <param name="ValidUntilUtc">Earliest clock expiration boundary (washout end, birthday, or 24h cap).</param>
/// <param name="SnapshotJson">Verified serialized <c>StewardClinicalPassportDto</c> JSON.</param>
/// <param name="IsCurrent">True when active.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
public sealed record StewardSnapshotRecord(
    Guid SnapshotId,
    Guid PatientId,
    int VersionNumber,
    long SourceRevision,
    string SourceWatermarkSha256,
    string EngineBundleVersion,
    DateTimeOffset ValidUntilUtc,
    string SnapshotJson,
    bool IsCurrent,
    DateTimeOffset CreatedAtUtc);
