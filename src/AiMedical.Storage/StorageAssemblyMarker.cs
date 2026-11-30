using System.Reflection;

namespace AiMedical.Storage;

/// <summary>
/// Assembly reference marker for the <c>AiMedical.Storage</c> layer.
/// </summary>
public static class StorageAssemblyMarker
{
    /// <summary>
    /// Gets the <see cref="System.Reflection.Assembly"/> for <c>AiMedical.Storage</c>.
    /// </summary>
    public static Assembly Assembly => typeof(StorageAssemblyMarker).Assembly;
}
