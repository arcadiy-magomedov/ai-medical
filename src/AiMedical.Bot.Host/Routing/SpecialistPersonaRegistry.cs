using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Central registry of specialist agent personas provisioned as independent Telegram Forum Topics.
/// Add future specialist personas (such as Nutritionist) here alongside their <see cref="TopicPurpose"/> handler.
/// </summary>
internal static class SpecialistPersonaRegistry
{
    public static IReadOnlyList<SpecialistPersonaDescriptor> DefaultSelfPersonas { get; } =
    [
        new SpecialistPersonaDescriptor(
            Purpose: TopicPurpose.Clinical,
            ProvisionOnOnboarding: true,
            FormatTopicTitle: static patient => BotLocalizedTextCatalog.FormatGeneralistTopicTitle(patient.DisplayName)),
        new SpecialistPersonaDescriptor(
            Purpose: TopicPurpose.PersonalTrainer,
            ProvisionOnOnboarding: true,
            FormatTopicTitle: static patient => BotLocalizedTextCatalog.FormatTrainerTopicTitle(patient.DisplayName)),
    ];

    public static string FormatSelfTopicTitle(TopicPurpose purpose, PatientProfile patient)
    {
        ArgumentNullException.ThrowIfNull(patient);

        foreach (SpecialistPersonaDescriptor descriptor in DefaultSelfPersonas)
        {
            if (descriptor.Purpose == purpose)
            {
                return descriptor.FormatTopicTitle(patient);
            }
        }

        return BotLocalizedTextCatalog.FormatGeneralistTopicTitle(patient.DisplayName);
    }
}
