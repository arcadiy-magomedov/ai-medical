using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Declarative descriptor for a dedicated per-persona Telegram Forum Topic (for example, Generalist doctor, Personal Trainer, or future Nutritionist).
/// </summary>
/// <param name="Purpose">Control-plane capability and session isolation purpose.</param>
/// <param name="ProvisionOnOnboarding">True when this persona topic is created automatically as soon as onboarding completes.</param>
/// <param name="FormatTopicTitle">Formatter producing the Telegram Forum Topic title for a given <see cref="PatientProfile"/>.</param>
internal sealed record SpecialistPersonaDescriptor(
    TopicPurpose Purpose,
    bool ProvisionOnOnboarding,
    Func<PatientProfile, string> FormatTopicTitle);
