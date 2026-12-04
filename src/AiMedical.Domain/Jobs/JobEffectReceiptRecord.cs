namespace AiMedical.Domain.Jobs;

/// <summary>
/// Idempotent receipt recorded atomically alongside vault side effects and stage checkpoints in <c>medical.db.job_effect_receipts</c> (<c>SPEC-11</c> H14).
/// </summary>
/// <param name="JobId">Owning job UUIDv7 identifier.</param>
/// <param name="StepKey">Deterministic stage/effect step key.</param>
/// <param name="EffectEntityId">Persisted entity identifier produced by the side effect.</param>
/// <param name="ReceiptJson">Serialized result receipt JSON replayed on crash recovery.</param>
/// <param name="CreatedAtUtc">UTC creation timestamp.</param>
public sealed record JobEffectReceiptRecord(
    Guid JobId,
    string StepKey,
    string EffectEntityId,
    string ReceiptJson,
    DateTimeOffset CreatedAtUtc);
