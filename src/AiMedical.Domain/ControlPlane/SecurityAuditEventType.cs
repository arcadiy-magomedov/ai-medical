using System.ComponentModel;
using System.Text.Json.Serialization;
using AiMedical.Domain.Configuration;

namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Enumerates security-sensitive lifecycle events persisted in append-only <c>control.db.security_audit_events</c>.
/// </summary>
[TypeConverter(typeof(SnakeCaseEnumTypeConverter<SecurityAuditEventType>))]
[JsonConverter(typeof(JsonStringEnumConverter<SecurityAuditEventType>))]
public enum SecurityAuditEventType
{
    /// <summary>
    /// Account vault and initial invite provisioned via <c>aimed user create</c>.
    /// </summary>
    [JsonStringEnumMemberName("account_provisioned")]
    AccountProvisioned = 0,

    /// <summary>
    /// Account lifecycle status transitioned (for example, suspended or revoked).
    /// </summary>
    [JsonStringEnumMemberName("account_status_changed")]
    AccountStatusChanged = 1,

    /// <summary>
    /// Primary <c>self</c> patient record created and account activated.
    /// </summary>
    [JsonStringEnumMemberName("onboarding_completed")]
    OnboardingCompleted = 2,

    /// <summary>
    /// Single-use onboarding invite issued or regenerated.
    /// </summary>
    [JsonStringEnumMemberName("invite_issued")]
    InviteIssued = 3,

    /// <summary>
    /// Single-use onboarding invite redeemed in a private chat.
    /// </summary>
    [JsonStringEnumMemberName("invite_redeemed")]
    InviteRedeemed = 4,

    /// <summary>
    /// Unconsumed invite revoked by operator action.
    /// </summary>
    [JsonStringEnumMemberName("invite_revoked")]
    InviteRevoked = 5,

    /// <summary>
    /// Invite silently burned after appearing in a non-private group, supergroup, or channel.
    /// </summary>
    [JsonStringEnumMemberName("invite_revoked_leaked_in_group")]
    InviteRevokedLeakedInGroup = 6,

    /// <summary>
    /// Invalid, expired, or replayed invite redemption attempt rejected.
    /// </summary>
    [JsonStringEnumMemberName("invite_rejected")]
    InviteRejected = 7,

    /// <summary>
    /// Inbound update from an unallowlisted, non-private, or revoked sender silently dropped.
    /// </summary>
    [JsonStringEnumMemberName("unauthorized_update_dropped")]
    UnauthorizedUpdateDropped = 8,

    /// <summary>
    /// Message in an unmapped Forum Topic blocked without falling back to <c>self</c>.
    /// </summary>
    [JsonStringEnumMemberName("unmapped_topic_blocked")]
    UnmappedTopicBlocked = 9,

    /// <summary>
    /// Forum Topic or General thread bound to a <c>(PatientId, TopicPurpose)</c> route.
    /// </summary>
    [JsonStringEnumMemberName("topic_route_bound")]
    TopicRouteBound = 10,

    /// <summary>
    /// Topic route archived.
    /// </summary>
    [JsonStringEnumMemberName("topic_route_archived")]
    TopicRouteArchived = 11,

    /// <summary>
    /// Uploaded clinical document header verified against active patient Name and DateOfBirth.
    /// </summary>
    [JsonStringEnumMemberName("pdf_identity_verified")]
    PdfIdentityVerified = 12,

    /// <summary>
    /// Uploaded clinical document quarantined due to Name/DOB mismatch or missing header.
    /// </summary>
    [JsonStringEnumMemberName("pdf_identity_quarantined")]
    PdfIdentityQuarantined = 13,

    /// <summary>
    /// Quarantined upload rerouted to a matching household dependant profile.
    /// </summary>
    [JsonStringEnumMemberName("pdf_identity_rerouted")]
    PdfIdentityRerouted = 14,

    /// <summary>
    /// Name alias confirmed for an upload with exact matching DateOfBirth.
    /// </summary>
    [JsonStringEnumMemberName("pdf_identity_confirmed_alias")]
    PdfIdentityConfirmedAlias = 15,

    /// <summary>
    /// Quarantined upload discarded and encrypted blob unlinked.
    /// </summary>
    [JsonStringEnumMemberName("pdf_identity_discarded")]
    PdfIdentityDiscarded = 16,

    /// <summary>
    /// Clinical document deleted at user request.
    /// </summary>
    [JsonStringEnumMemberName("document_deleted")]
    DocumentDeleted = 17,

    /// <summary>
    /// Vault export executed.
    /// </summary>
    [JsonStringEnumMemberName("vault_exported")]
    VaultExported = 18,

    /// <summary>
    /// SQLCipher or AEAD blob integrity verification failure detected.
    /// </summary>
    [JsonStringEnumMemberName("vault_integrity_error")]
    VaultIntegrityError = 19,

    /// <summary>
    /// Primary-care General Physician routed a structured referral to an installed local specialist persona (<c>SPEC-14</c>).
    /// </summary>
    [JsonStringEnumMemberName("specialist_referral_routed")]
    SpecialistReferralRouted = 20,

    /// <summary>
    /// Primary-care General Physician identified need for an external subspecialty not yet installed in the app (<c>SPEC-14</c>).
    /// </summary>
    [JsonStringEnumMemberName("uninstalled_specialist_referral_requested")]
    UninstalledSpecialistReferralRequested = 21,
}
