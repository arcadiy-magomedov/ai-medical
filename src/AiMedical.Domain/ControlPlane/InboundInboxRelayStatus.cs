namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Tracks the cross-database relay state of a deduplicated Telegram update in <c>control.db.inbound_update_inbox</c> (<c>SPEC-11</c> H13).
/// </summary>
public enum InboundInboxRelayStatus
{
    /// <summary>
    /// Accepted in <c>control.db</c> alongside <c>processed_updates</c> and awaiting relay into <c>medical.db.background_jobs</c>.
    /// </summary>
    AcceptedPendingDispatch = 0,

    /// <summary>
    /// Successfully relayed into the target tenant's <c>medical.db.background_jobs</c> table.
    /// </summary>
    Dispatched = 1,

    /// <summary>
    /// Aborted prior to dispatch because the owning account or binding was revoked.
    /// </summary>
    AbortedRevoked = 2,
}
