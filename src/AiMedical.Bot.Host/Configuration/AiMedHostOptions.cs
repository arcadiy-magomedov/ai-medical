using AiMedical.Domain.Primitives;

namespace AiMedical.Bot.Host.Configuration;

/// <summary>
/// Typed host configuration bound to <c>AIMED__*</c> and <c>COPILOT_TELEMETRY_DISABLED</c> (ADR-001, ADR-007 &amp; ADR-011).
/// </summary>
internal sealed record AiMedHostOptions
{
    /// <summary>
    /// Configuration section name (<c>AiMed</c>).
    /// </summary>
    public const string SectionName = "AiMed";

    /// <summary>
    /// Gets the resolved <c>{DataRoot}</c> directory path following the 3-tier ADR-011 precedence (<c>--data-root</c> &gt; <c>AIMED__DATAROOT</c> &gt; platform default).
    /// </summary>
    public string DataRoot { get; init; } = DataRootResolver.DevelopmentDefaultDataRoot;

    /// <summary>
    /// Gets the single-use invite TTL in minutes (<c>5..1440</c>, default <c>30</c>).
    /// </summary>
    public int InviteTtlMinutes { get; init; } = 30;

    /// <summary>
    /// Gets a value indicating whether <c>COPILOT_TELEMETRY_DISABLED</c> evaluated to <see langword="true"/> or <c>1</c>.
    /// </summary>
    public bool CopilotTelemetryDisabled { get; init; } = true;

    /// <summary>
    /// Gets the optional headless GitHub authentication token resolved from <c>COPILOT_GITHUB_TOKEN</c>, <c>GH_TOKEN</c>, or <c>GITHUB_TOKEN</c>.
    /// </summary>
    public string? GitHubToken { get; init; }

    /// <summary>
    /// Gets the empty read-only filesystem jail path under <see cref="DataRoot"/> used by <c>CopilotClientMode.Empty</c>.
    /// </summary>
    public string EmptyJailDirectory => Path.Combine(Path.GetFullPath(DataRoot), "runtime", "empty-jail");

    /// <summary>
    /// Gets the dedicated owner-only writable state directory under <see cref="DataRoot"/> used by the Copilot runtime.
    /// </summary>
    public string CopilotStateDirectory => Path.Combine(Path.GetFullPath(DataRoot), "runtime", "copilot-state");
}
