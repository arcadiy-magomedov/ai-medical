using System.Diagnostics.CodeAnalysis;

namespace AiMedical.Cli;

[SuppressMessage("Major Code Smell", "S3871:Exception types should be \"public\"", Justification = "Executable assembly enforces CA1515 internal visibility.")]
internal sealed class CliCommandException : Exception
{
    public CliCommandException()
        : base("CLI command failed.")
    {
        ExitCode = CliExitCode.UnexpectedError;
    }

    public CliCommandException(string message)
        : base(message)
    {
        ExitCode = CliExitCode.UnexpectedError;
    }

    public CliCommandException(string message, Exception innerException)
        : base(message, innerException)
    {
        ExitCode = CliExitCode.UnexpectedError;
    }

    public CliCommandException(CliExitCode exitCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ExitCode = exitCode;
    }

    public CliExitCode ExitCode { get; }
}
