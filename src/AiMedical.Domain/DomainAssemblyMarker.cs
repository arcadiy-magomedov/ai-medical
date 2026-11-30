using System.Reflection;

namespace AiMedical.Domain;

/// <summary>
/// Assembly reference marker for the core <c>AiMedical.Domain</c> layer.
/// </summary>
public static class DomainAssemblyMarker
{
    /// <summary>
    /// Gets the <see cref="System.Reflection.Assembly"/> for <c>AiMedical.Domain</c>.
    /// </summary>
    public static Assembly Assembly => typeof(DomainAssemblyMarker).Assembly;
}
