using System.Reflection;

namespace AiMedical.Harness;

/// <summary>
/// Assembly reference marker for the <c>AiMedical.Harness</c> layer.
/// </summary>
public static class HarnessAssemblyMarker
{
    /// <summary>
    /// Gets the <see cref="System.Reflection.Assembly"/> for <c>AiMedical.Harness</c>.
    /// </summary>
    public static Assembly Assembly => typeof(HarnessAssemblyMarker).Assembly;
}
