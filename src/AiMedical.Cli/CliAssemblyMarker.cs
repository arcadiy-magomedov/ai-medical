using System.Reflection;

namespace AiMedical.Cli;

/// <summary>
/// Assembly reference marker for the <c>AiMedical.Cli</c> (<c>aimed</c>) operator CLI.
/// </summary>
internal static class CliAssemblyMarker
{
    /// <summary>
    /// Gets the <see cref="System.Reflection.Assembly"/> for <c>AiMedical.Cli</c>.
    /// </summary>
    internal static Assembly Assembly => typeof(CliAssemblyMarker).Assembly;
}
