namespace AiMedical.Domain.Primitives;

/// <summary>
/// Resolves the <c>{DataRoot}</c> directory path according to the canonical ADR-011 3-tier precedence order.
/// </summary>
public static class DataRootResolver
{
    /// <summary>
    /// Default Linux production data root path.
    /// </summary>
    public const string LinuxDefaultDataRoot = "/var/lib/aimed";

    /// <summary>
    /// Default Windows fallback <c>ProgramData</c> directory when <c>%ProgramData%</c> is not provided.
    /// </summary>
    public const string DefaultWindowsProgramData = @"C:\ProgramData";

    /// <summary>
    /// Default local development data root path.
    /// </summary>
    public const string DevelopmentDefaultDataRoot = "./data";

    /// <summary>
    /// Resolves the effective <c>DataRoot</c> directory using strict 3-tier precedence:
    /// (1) <c>--data-root</c> CLI argument, (2) <c>AIMED__DATAROOT</c> environment variable,
    /// (3) platform/environment default (<c>./data</c> in development, <c>/var/lib/aimed</c> on Linux, or <c>%ProgramData%\AiMedical</c> on Windows).
    /// </summary>
    /// <param name="cliDataRoot">Optional explicit <c>--data-root</c> CLI option value (Tier 1).</param>
    /// <param name="envDataRoot">Optional <c>AIMED__DATAROOT</c> environment variable value (Tier 2).</param>
    /// <param name="isLinux">Indicates whether the target host operating system is Linux.</param>
    /// <param name="isWindows">Indicates whether the target host operating system is Windows.</param>
    /// <param name="isDevelopment">Indicates whether the host environment is <c>Development</c>.</param>
    /// <param name="windowsProgramData">The <c>%ProgramData%</c> base directory on Windows hosts.</param>
    /// <returns>The resolved data root directory string.</returns>
    /// <exception cref="ArgumentException">Thrown when both <paramref name="isLinux"/> and <paramref name="isWindows"/> are <see langword="true"/>.</exception>
    public static string Resolve(
        string? cliDataRoot,
        string? envDataRoot,
        bool isLinux,
        bool isWindows,
        bool isDevelopment,
        string? windowsProgramData)
    {
        if (isLinux && isWindows)
        {
            throw new ArgumentException("Host platform cannot simultaneously be both Linux and Windows.", nameof(isWindows));
        }

        if (!string.IsNullOrWhiteSpace(cliDataRoot))
        {
            return cliDataRoot.Trim();
        }

        if (!string.IsNullOrWhiteSpace(envDataRoot))
        {
            return envDataRoot.Trim();
        }

        if (isDevelopment)
        {
            return DevelopmentDefaultDataRoot;
        }

        if (isLinux)
        {
            return LinuxDefaultDataRoot;
        }

        if (isWindows)
        {
            string baseProgramData = string.IsNullOrWhiteSpace(windowsProgramData)
                ? DefaultWindowsProgramData
                : windowsProgramData.Trim().TrimEnd('\\', '/');

            return $@"{baseProgramData}\AiMedical";
        }

        return DevelopmentDefaultDataRoot;
    }

    /// <summary>
    /// Resolves the effective <c>DataRoot</c> directory for the current host operating system.
    /// </summary>
    /// <param name="cliDataRoot">Optional explicit <c>--data-root</c> CLI option value (Tier 1).</param>
    /// <param name="envDataRoot">Optional <c>AIMED__DATAROOT</c> environment variable value (Tier 2).</param>
    /// <param name="isDevelopment">Indicates whether the host environment is <c>Development</c>.</param>
    /// <returns>The resolved data root directory string.</returns>
    public static string ResolveCurrentPlatform(string? cliDataRoot, string? envDataRoot, bool isDevelopment)
    {
        bool isWindows = OperatingSystem.IsWindows();
        string? programData = isWindows
            ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            : null;

        return Resolve(
            cliDataRoot,
            envDataRoot,
            OperatingSystem.IsLinux(),
            isWindows,
            isDevelopment,
            programData);
    }
}
