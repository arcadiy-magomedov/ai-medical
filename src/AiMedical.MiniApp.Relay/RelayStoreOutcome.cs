namespace AiMedical.MiniApp.Relay;

/// <summary>
/// Enumeration of bounded store admission outcomes in <see cref="EphemeralRelayStore"/>.
/// </summary>
internal enum RelayStoreOutcome
{
    /// <summary>Operation succeeded.</summary>
    Ok = 0,

    /// <summary>Mailbox does not exist or expired (<c>404</c>).</summary>
    NotFound = 1,

    /// <summary>Capability token or host authorization rejected (<c>403</c>).</summary>
    Forbidden = 2,

    /// <summary>Payload malformed or exceeded structural size limit (<c>400</c> / <c>413</c>).</summary>
    InvalidPayload = 3,

    /// <summary>Per-mailbox or global memory quota reached; client must back off and retry (<c>429</c>).</summary>
    BackpressureQuotaExceeded = 4,

    /// <summary>Surface slot is not yet populated by <c>Bot.Host</c> (<c>204</c>).</summary>
    Pending = 5,
}
