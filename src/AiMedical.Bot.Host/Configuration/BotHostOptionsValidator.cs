using System.Text.RegularExpressions;
using AiMedical.Domain.Configuration;
using Microsoft.Extensions.Options;

namespace AiMedical.Bot.Host.Configuration;

/// <summary>
/// Fail-closed startup validators for <see cref="TelegramOptions"/>, <see cref="AiMedHostOptions"/>, and <see cref="LlmInferenceOptions"/>,
/// ensuring zero secret material ever appears in validation failure messages.
/// </summary>
internal sealed partial class BotHostOptionsValidator :
    IValidateOptions<TelegramOptions>,
    IValidateOptions<AiMedHostOptions>,
    IValidateOptions<LlmInferenceOptions>,
    IValidateOptions<MiniAppOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, TelegramOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];

        if (string.IsNullOrWhiteSpace(options.BotToken) || !BotTokenRegex().IsMatch(options.BotToken.Trim()))
        {
            failures.Add("TELEGRAM__BOTTOKEN is missing or does not match the required '<bot_id>:<secret>' format.");
        }

        string normalizedUsername = options.NormalizedBotUsername;
        if (string.IsNullOrWhiteSpace(normalizedUsername) || !BotUsernameRegex().IsMatch(normalizedUsername))
        {
            failures.Add("TELEGRAM__BOTUSERNAME is missing or does not match '^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$'.");
        }

        if (options.PollTimeoutSeconds is < 1 or > 50)
        {
            failures.Add("TelegramOptions.PollTimeoutSeconds must be between 1 and 50 seconds.");
        }

        if (options.PollLimit is < 1 or > 100)
        {
            failures.Add("TelegramOptions.PollLimit must be between 1 and 100 updates.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, AiMedHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];

        if (string.IsNullOrWhiteSpace(options.DataRoot))
        {
            failures.Add("AiMedHostOptions.DataRoot must resolve to a non-empty directory path.");
        }

        if (options.InviteTtlMinutes is < 5 or > 1440)
        {
            failures.Add("AIMED__INVITETTLMINUTES must be between 5 and 1440 minutes.");
        }

        if (!options.CopilotTelemetryDisabled)
        {
            failures.Add("COPILOT_TELEMETRY_DISABLED must be set to 'true' or '1' before starting AiMedical.Bot.Host.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, LlmInferenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        InferenceValidationResult validation = InferenceOptionsValidator.Validate(options);
        if (validation.IsValid)
        {
            return ValidateOptionsResult.Success;
        }

        IReadOnlyList<string> failures = validation.Errors.Count > 0
            ? validation.Errors
            : ["LlmInferenceOptions failed ADR-008/ADR-010 validation."];
        return ValidateOptionsResult.Fail(failures);
    }

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, MiniAppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        List<string> failures = [];
        if (!IsValidHttpsUri(options.PublicBaseUrl))
        {
            failures.Add("AIMED__MINIAPP__PUBLICBASEURL must be a valid absolute https:// URI when AIMED__MINIAPP__ENABLED is true.");
        }

        if (!IsValidRelayUri(options.EffectiveRelayBaseUrl, options.AllowLoopbackHttp))
        {
            failures.Add("AIMED__MINIAPP__RELAYBASEURL must be a valid https:// URI (or loopback http:// when AIMED__MINIAPP__ALLOWLOOPBACKHTTP=true).");
        }

        if (string.IsNullOrWhiteSpace(options.HostPublishToken) || options.HostPublishToken.Trim().Length < 24)
        {
            failures.Add("AIMED__MINIAPP__HOSTPUBLISHTOKEN must be at least 24 characters when AIMED__MINIAPP__ENABLED is true.");
        }

        if (options.SessionTtlMinutes is < 5 or > 10080)
        {
            failures.Add("AIMED__MINIAPP__SESSIONTTLMINUTES must be between 5 and 10080 minutes.");
        }

        if (options.PollWaitSeconds is < 1 or > 50)
        {
            failures.Add("AIMED__MINIAPP__POLLWAITSECONDS must be between 1 and 50 seconds.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsValidHttpsUri(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && Uri.TryCreate(raw.Trim(), UriKind.Absolute, out Uri? uri)
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Fragment);

    private static bool IsValidRelayUri(string? raw, bool allowLoopbackHttp)
    {
        if (IsValidHttpsUri(raw))
        {
            return true;
        }

        return allowLoopbackHttp
            && !string.IsNullOrWhiteSpace(raw)
            && Uri.TryCreate(raw.Trim(), UriKind.Absolute, out Uri? uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && uri.IsLoopback;
    }

    [GeneratedRegex(@"^\d{6,12}:[A-Za-z0-9_-]{30,64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BotTokenRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{3,30}[Bb][Oo][Tt]$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BotUsernameRegex();
}
