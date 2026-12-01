namespace AiMedical.Domain.ControlPlane;

/// <summary>
/// Represents the atomic outcome of attempting to redeem an onboarding invite token in a private Telegram chat.
/// </summary>
/// <param name="Status">Deterministic redemption status.</param>
/// <param name="Account">Resolved account record when <paramref name="Status"/> is <see cref="InviteRedemptionStatus.Redeemed"/>.</param>
/// <param name="Binding">Created <see cref="TelegramBindingRecord"/> when <paramref name="Status"/> is <see cref="InviteRedemptionStatus.Redeemed"/>.</param>
/// <param name="Invite">Updated <see cref="OnboardingInviteRecord"/> when matched.</param>
public sealed record InviteRedemptionResult(
    InviteRedemptionStatus Status,
    AccountRecord? Account,
    TelegramBindingRecord? Binding,
    OnboardingInviteRecord? Invite);
