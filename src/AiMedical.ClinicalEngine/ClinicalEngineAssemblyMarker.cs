using System.Reflection;

namespace AiMedical.ClinicalEngine;

/// <summary>
/// Assembly reference marker for the deterministic <c>AiMedical.ClinicalEngine</c> layer.
/// </summary>
public static class ClinicalEngineAssemblyMarker
{
    /// <summary>
    /// Gets the <see cref="System.Reflection.Assembly"/> for <c>AiMedical.ClinicalEngine</c>.
    /// </summary>
    public static Assembly Assembly => typeof(ClinicalEngineAssemblyMarker).Assembly;
}
