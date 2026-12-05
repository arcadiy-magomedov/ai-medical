namespace AiMedical.Domain.Ui;

/// <summary>
/// Classification of atomic <c>Message.WebAppData</c> verification and compare-and-swap against <c>medical.db.ui_sessions</c>.
/// </summary>
public enum WebAppSessionClaimOutcome
{
    /// <summary>Session nonce, patient, chat, compartment, expiry, and active status all verified and updated atomically.</summary>
    Accepted = 0,

    /// <summary>Session UUID does not exist in the vault.</summary>
    NotFound = 1,

    /// <summary>Per-session CSPRNG <c>session_nonce</c> did not match (forged <c>WebAppData</c>).</summary>
    InvalidNonce = 2,

    /// <summary>Patient ID, Telegram chat ID, or <c>TopicPurpose</c> compartment did not match the active route.</summary>
    WrongPatientOrCompartment = 3,

    /// <summary>Session was already completed, safety-held, cancelled, revoked, or past <c>expires_at_utc</c> (replay blocked).</summary>
    ExpiredOrAlreadyResolved = 4,
}
