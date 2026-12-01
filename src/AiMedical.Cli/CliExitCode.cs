namespace AiMedical.Cli;

/// <summary>
/// Canonical deterministic process exit codes emitted by the <c>aimed</c> (<c>AiMedical.Cli</c>) operator CLI (<c>specs/04</c> §2.2).
/// </summary>
internal enum CliExitCode
{
    /// <summary>
    /// Command succeeded cleanly (or all mandatory <c>aimed doctor</c> checks passed).
    /// </summary>
    Success = 0,

    /// <summary>
    /// Unhandled internal failure.
    /// </summary>
    UnexpectedError = 1,

    /// <summary>
    /// Missing required option, unknown flag, malformed UUID, invalid <c>--status</c>, empty <c>--display-name</c>, or <c>--ttl-minutes</c> outside <c>5..1440</c>.
    /// </summary>
    InvalidUsage = 2,

    /// <summary>
    /// Missing or invalid <c>TELEGRAM__BOTUSERNAME</c>, <c>COPILOT_TELEMETRY_DISABLED != true</c>, invalid <c>AIMED__MASTERKEYBASE64</c>, or invalid <c>DataRoot</c> configuration.
    /// </summary>
    ConfigurationError = 3,

    /// <summary>
    /// Specified <c>--user-id</c> does not exist in <c>control.db</c>.
    /// </summary>
    UserNotFound = 4,

    /// <summary>
    /// Illegal account lifecycle transition (for example, regenerating an invite for a revoked user or a bound user without <c>--rebind</c>).
    /// </summary>
    StateConflict = 5,

    /// <summary>
    /// Filesystem permission/ACL error, I/O error, or SQLCipher lock/authentication/integrity failure.
    /// </summary>
    StorageFailure = 6,

    /// <summary>
    /// One or more mandatory <c>aimed doctor</c> operational validation checks failed.
    /// </summary>
    DoctorFailed = 7,
}
