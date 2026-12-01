using Azure.Core;

namespace AiMedical.Cli;

internal sealed record CliInvocationContext(
    TextWriter Stdout,
    TextWriter Stderr,
    IReadOnlyDictionary<string, string?> Environment,
    TimeProvider TimeProvider,
    HttpMessageHandler? HttpHandler,
    TokenCredential? TokenCredentialOverride,
    CliSecretRedactor Redactor,
    string? CliDataRoot,
    bool CliDataRootExplicit,
    string? CliBotUsername,
    bool CliBotUsernameExplicit,
    bool JsonOutput);
