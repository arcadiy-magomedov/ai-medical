using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Declarative descriptor for a local specialist agent persona exposed as a dedicated Private-Chat Forum Topic
/// and/or Telegram Managed Bot (for example, General Physician, Personal Trainer, Nutritionist, or Diabetologist).
/// </summary>
/// <param name="PersonaKind">Canonical local specialist persona identifier.</param>
/// <param name="Purpose">Control-plane topic purpose isolating sessions and routing.</param>
/// <param name="TopicIconColor">Telegram Forum Topic RGB color (<c>0x6FB9F0</c>, <c>0x8EEE98</c>, <c>0xFFD67E</c>, <c>0xCB86DB</c>, etc.).</param>
/// <param name="ProvisionOnOnboarding">True when this persona topic is created automatically as soon as onboarding completes.</param>
/// <param name="BotUsernameSuffix">Suggested suffix used in <c>https://t.me/newbot/...</c> Managed Bot links.</param>
/// <param name="DefaultBotDisplayName">Clean zero-emoji display name for a Managed Specialist Bot.</param>
/// <param name="FormatTopicTitle">Formatter producing the Private-Chat Forum Topic title for a given <see cref="PatientProfile"/>.</param>
/// <param name="FormatLocalizedTopicTitle">Optional locale-aware formatter producing the localized Forum Topic title.</param>
internal sealed record SpecialistPersonaDescriptor(
    SpecialistPersonaKind PersonaKind,
    TopicPurpose Purpose,
    int TopicIconColor,
    bool ProvisionOnOnboarding,
    string BotUsernameSuffix,
    string DefaultBotDisplayName,
    Func<PatientProfile, string> FormatTopicTitle,
    Func<PatientProfile, string, string>? FormatLocalizedTopicTitle = null)
{
    public string ResolveTopicTitle(PatientProfile patient, string locale) =>
        FormatLocalizedTopicTitle is not null
            ? FormatLocalizedTopicTitle(patient, locale)
            : FormatTopicTitle(patient);
}
