using AiMedical.Domain.Clinical;
using AiMedical.Domain.Primitives;

namespace AiMedical.Bot.Host.Routing;

/// <summary>
/// Central registry of local specialist personas exposed as Private-Chat Forum Topics and/or Telegram Managed Bots.
/// Add future specialist personas (such as Cardiologist or Endocrinologist) here alongside their <see cref="SpecialistPersonaKind"/>.
/// </summary>
internal static class SpecialistPersonaRegistry
{
    public const int BlueTopicColor = 0x6FB9F0;
    public const int GreenTopicColor = 0x8EEE98;
    public const int AmberTopicColor = 0xFFD67E;
    public const int LavenderTopicColor = 0xCB86DB;

    public static IReadOnlyList<SpecialistPersonaDescriptor> DefaultSelfPersonas { get; } =
    [
        new SpecialistPersonaDescriptor(
            PersonaKind: SpecialistPersonaKind.GeneralPhysician,
            Purpose: TopicPurpose.Clinical,
            TopicIconColor: BlueTopicColor,
            ProvisionOnOnboarding: true,
            BotUsernameSuffix: "gp_bot",
            DefaultBotDisplayName: "General Physician",
            FormatTopicTitle: static patient => BotLocalizedTextCatalog.FormatGeneralistTopicTitle(patient.DisplayName)),
        new SpecialistPersonaDescriptor(
            PersonaKind: SpecialistPersonaKind.PersonalTrainer,
            Purpose: TopicPurpose.PersonalTrainer,
            TopicIconColor: GreenTopicColor,
            ProvisionOnOnboarding: true,
            BotUsernameSuffix: "trainer_bot",
            DefaultBotDisplayName: "Personal Trainer",
            FormatTopicTitle: static patient => BotLocalizedTextCatalog.FormatTrainerTopicTitle(patient.DisplayName)),
        new SpecialistPersonaDescriptor(
            PersonaKind: SpecialistPersonaKind.Nutritionist,
            Purpose: TopicPurpose.Nutritionist,
            TopicIconColor: AmberTopicColor,
            ProvisionOnOnboarding: false,
            BotUsernameSuffix: "nutrition_bot",
            DefaultBotDisplayName: "Nutritionist",
            FormatTopicTitle: static patient => FormatNamedSpecialistTopicTitle("Nutritionist", patient.DisplayName)),
        new SpecialistPersonaDescriptor(
            PersonaKind: SpecialistPersonaKind.Diabetologist,
            Purpose: TopicPurpose.Diabetologist,
            TopicIconColor: LavenderTopicColor,
            ProvisionOnOnboarding: false,
            BotUsernameSuffix: "diabetes_bot",
            DefaultBotDisplayName: "Diabetologist",
            FormatTopicTitle: static patient => FormatNamedSpecialistTopicTitle("Diabetologist", patient.DisplayName)),
    ];

    public static SpecialistPersonaDescriptor GetByPersona(SpecialistPersonaKind persona)
    {
        foreach (SpecialistPersonaDescriptor descriptor in DefaultSelfPersonas)
        {
            if (descriptor.PersonaKind == persona)
            {
                return descriptor;
            }
        }

        return DefaultSelfPersonas[0];
    }

    public static SpecialistPersonaDescriptor GetByPurpose(TopicPurpose purpose)
    {
        foreach (SpecialistPersonaDescriptor descriptor in DefaultSelfPersonas)
        {
            if (descriptor.Purpose == purpose)
            {
                return descriptor;
            }
        }

        return DefaultSelfPersonas[0];
    }

    public static string FormatSelfTopicTitle(TopicPurpose purpose, PatientProfile patient)
    {
        ArgumentNullException.ThrowIfNull(patient);
        return GetByPurpose(purpose).FormatTopicTitle(patient);
    }

    public static SpecialistPersonaKind InferPersonaFromManagedBotMetadata(string? botUsername, string? botDisplayName)
    {
        string combined = $"{botUsername ?? string.Empty} {botDisplayName ?? string.Empty}".ToUpperInvariant();
        if (combined.Contains("DIABET", StringComparison.Ordinal) || combined.Contains("ENDOCRIN", StringComparison.Ordinal))
        {
            return SpecialistPersonaKind.Diabetologist;
        }

        if (combined.Contains("NUTRI", StringComparison.Ordinal) || combined.Contains("DIET", StringComparison.Ordinal))
        {
            return SpecialistPersonaKind.Nutritionist;
        }

        if (combined.Contains("TRAIN", StringComparison.Ordinal) || combined.Contains("COACH", StringComparison.Ordinal) || combined.Contains("FIT", StringComparison.Ordinal))
        {
            return SpecialistPersonaKind.PersonalTrainer;
        }

        return SpecialistPersonaKind.GeneralPhysician;
    }

    private static string FormatNamedSpecialistTopicTitle(string specialistName, string displayName) =>
        string.IsNullOrWhiteSpace(displayName)
            ? specialistName
            : $"{specialistName} — {displayName.Trim()}";
}
