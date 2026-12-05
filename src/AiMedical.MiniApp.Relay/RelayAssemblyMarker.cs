using System.Reflection;

namespace AiMedical.MiniApp.Relay;

/// <summary>
/// Assembly marker for architecture dependency boundary verification of <c>AiMedical.MiniApp.Relay</c>.
/// </summary>
internal static class RelayAssemblyMarker
{
    /// <summary>
    /// Gets the <see cref="System.Reflection.Assembly"/> for <c>AiMedical.MiniApp.Relay</c>.
    /// </summary>
    public static Assembly Assembly => typeof(RelayAssemblyMarker).Assembly;
}
