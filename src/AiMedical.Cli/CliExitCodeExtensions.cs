namespace AiMedical.Cli;

internal static class CliExitCodeExtensions
{
    public static string ToErrorCode(this CliExitCode exitCode) =>
        exitCode switch
        {
            CliExitCode.Success => "ok",
            CliExitCode.InvalidUsage => "invalid_usage",
            CliExitCode.ConfigurationError => "configuration_error",
            CliExitCode.UserNotFound => "user_not_found",
            CliExitCode.StateConflict => "state_conflict",
            CliExitCode.StorageFailure => "storage_failure",
            CliExitCode.DoctorFailed => "doctor_failed",
            CliExitCode.UnexpectedError => "unexpected_error",
            _ => "unexpected_error",
        };
}
