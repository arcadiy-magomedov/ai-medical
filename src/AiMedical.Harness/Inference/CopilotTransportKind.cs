namespace AiMedical.Harness.Inference;

/// <summary>
/// Selects the local IPC transport used between <c>AiMedical.Harness</c> and the <c>Microsoft.Copilot.SDK</c> runtime.
/// </summary>
public enum CopilotTransportKind
{
    /// <summary>
    /// Anonymous OS standard input/output pipes (default; zero listening sockets).
    /// </summary>
    Stdio = 0,

    /// <summary>
    /// Ephemeral loopback TCP (<c>127.0.0.1:0</c>) protected by a per-boot CSPRNG token.
    /// </summary>
    LoopbackTcp = 1,
}
