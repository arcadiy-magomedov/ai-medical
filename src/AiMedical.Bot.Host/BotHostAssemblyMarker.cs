using System.Reflection;

namespace AiMedical.Bot.Host;

/// <summary>
/// Assembly reference marker for the <c>AiMedical.Bot.Host</c> worker host.
/// </summary>
internal static class BotHostAssemblyMarker
{
    /// <summary>
    /// Gets the <see cref="System.Reflection.Assembly"/> for <c>AiMedical.Bot.Host</c>.
    /// </summary>
    internal static Assembly Assembly => typeof(BotHostAssemblyMarker).Assembly;
}
