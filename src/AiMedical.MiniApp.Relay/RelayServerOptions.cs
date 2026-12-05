namespace AiMedical.MiniApp.Relay;

/// <summary>
/// Hardened configuration and memory-quota ceilings for the stateless <c>AiMedical.MiniApp.Relay</c> (<c>SPEC-13</c> Section 7, <c>F16</c>, <c>F17</c>).
/// </summary>
internal sealed record RelayServerOptions
{
    /// <summary>Maximum HTTP request body size (<c>65,536</c> bytes) enforced before buffering.</summary>
    public const long DefaultMaxRequestBodyBytes = 65_536;

    /// <summary>Default global memory byte ceiling (<c>128 MiB</c>).</summary>
    public const long DefaultMaxTotalMemoryBytes = 128L * 1024L * 1024L;

    /// <summary>Default maximum active mailboxes (<c>2,048</c>).</summary>
    public const int DefaultMaxActiveMailboxes = 2_048;

    /// <summary>Default maximum concurrent <c>launchNonceB64</c> surface slots per mailbox (<c>4</c>).</summary>
    public const int DefaultMaxLaunchNonceSlots = 4;

    /// <summary>Default maximum unacknowledged client events per mailbox (<c>32</c>).</summary>
    public const int DefaultMaxUnackedEventsPerMailbox = 32;

    /// <summary>Maximum serialized surface ciphertext payload bytes (<c>48 KiB</c>).</summary>
    public const int DefaultMaxSurfaceCiphertextBytes = 49_152;

    /// <summary>Maximum serialized client open/event frame bytes (<c>8 KiB</c>).</summary>
    public const int DefaultMaxEventFrameBytes = 8_192;

    /// <summary>Gets the shared bearer secret authenticating <c>AiMedical.Bot.Host</c> (<c>RELAY__HOSTPUBLISHTOKEN</c> or <c>AIMED__MINIAPP__HOSTPUBLISHTOKEN</c>).</summary>
    public required string HostPublishToken { get; init; }

    /// <summary>Gets the optional exact-match CORS origin (<c>RELAY__ALLOWEDORIGIN</c>; empty when mounted same-origin).</summary>
    public string? AllowedOrigin { get; init; }

    /// <summary>Gets the optional filesystem path to <c>web/miniapp/</c> static assets.</summary>
    public string? StaticWebRootPath { get; init; }

    /// <summary>Gets the global memory byte cap (<c>128 MiB</c> default).</summary>
    public long MaxTotalMemoryBytes { get; init; } = DefaultMaxTotalMemoryBytes;

    /// <summary>Gets the maximum active mailboxes (<c>2,048</c> default).</summary>
    public int MaxActiveMailboxes { get; init; } = DefaultMaxActiveMailboxes;

    /// <summary>Gets the maximum per-mailbox <c>launchNonceB64</c> slots (<c>4</c> default).</summary>
    public int MaxLaunchNonceSlots { get; init; } = DefaultMaxLaunchNonceSlots;

    /// <summary>Gets the maximum unacknowledged events per mailbox (<c>32</c> default).</summary>
    public int MaxUnackedEventsPerMailbox { get; init; } = DefaultMaxUnackedEventsPerMailbox;

    /// <summary>Gets the maximum surface ciphertext size in bytes (<c>48 KiB</c> default).</summary>
    public int MaxSurfaceCiphertextBytes { get; init; } = DefaultMaxSurfaceCiphertextBytes;

    /// <summary>Gets the maximum open/event frame size in bytes (<c>8 KiB</c> default).</summary>
    public int MaxEventFrameBytes { get; init; } = DefaultMaxEventFrameBytes;

    /// <summary>Gets the surface slot time-to-live (<c>120</c> seconds per <c>SPEC-13</c> Section 7.2).</summary>
    public TimeSpan SurfaceSlotTtl { get; init; } = TimeSpan.FromSeconds(120);
}
