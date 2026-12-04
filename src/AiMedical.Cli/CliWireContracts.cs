using System.Text.Json.Serialization;

namespace AiMedical.Cli;

internal static class CliWireContracts
{
    internal sealed record CliErrorDetailDto(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("exitCode")] int ExitCode,
        [property: JsonPropertyName("message")] string Message);

    internal sealed record CliErrorEnvelopeDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("error")] CliErrorDetailDto Error);

    internal sealed record UserCreateJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("userId")] string UserId,
        [property: JsonPropertyName("displayName")] string DisplayName,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("vaultPath")] string VaultPath,
        [property: JsonPropertyName("expiresAtUtc")] string ExpiresAtUtc,
        [property: JsonPropertyName("onboardingUrl")] string OnboardingUrl);

    internal sealed record UserListItemDto(
        [property: JsonPropertyName("userId")] string UserId,
        [property: JsonPropertyName("displayName")] string DisplayName,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("telegramUserId")] long? TelegramUserId,
        [property: JsonPropertyName("telegramChatId")] long? TelegramChatId,
        [property: JsonPropertyName("createdAtUtc")] string CreatedAtUtc,
        [property: JsonPropertyName("expiresAtUtc")] string? ExpiresAtUtc,
        [property: JsonPropertyName("inviteState")] string InviteState);

    internal sealed record UserListJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("count")] int Count,
        [property: JsonPropertyName("users")] IReadOnlyList<UserListItemDto> Users);

    internal sealed record InviteRegenerateJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("userId")] string UserId,
        [property: JsonPropertyName("inviteId")] string InviteId,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("rebind")] bool Rebind,
        [property: JsonPropertyName("invalidatedInviteCount")] int InvalidatedInviteCount,
        [property: JsonPropertyName("expiresAtUtc")] string ExpiresAtUtc,
        [property: JsonPropertyName("onboardingUrl")] string OnboardingUrl);

    internal sealed record UserRevokeJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("userId")] string UserId,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("revokedAtUtc")] string RevokedAtUtc,
        [property: JsonPropertyName("reason")] string? Reason,
        [property: JsonPropertyName("vaultPurged")] bool VaultPurged);

    internal sealed record DoctorCheckItemDto(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("detail")] string Detail);

    internal sealed record DoctorJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("healthy")] bool Healthy,
        [property: JsonPropertyName("exitCode")] int ExitCode,
        [property: JsonPropertyName("passedCount")] int PassedCount,
        [property: JsonPropertyName("warningCount")] int WarningCount,
        [property: JsonPropertyName("failedCount")] int FailedCount,
        [property: JsonPropertyName("totalChecks")] int TotalChecks,
        [property: JsonPropertyName("checks")] IReadOnlyList<DoctorCheckItemDto> Checks);

    internal sealed record VocabularyVerifyJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("bundleVersion")] string BundleVersion,
        [property: JsonPropertyName("loincCodeCount")] int LoincCodeCount,
        [property: JsonPropertyName("aliasKeyCount")] int AliasKeyCount,
        [property: JsonPropertyName("icpc3Count")] int Icpc3Count,
        [property: JsonPropertyName("molarAnalyteCount")] int MolarAnalyteCount,
        [property: JsonPropertyName("biologicalVariationCount")] int BiologicalVariationCount);

    internal sealed record RecodeJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("bundleVersion")] string BundleVersion,
        [property: JsonPropertyName("vaultCount")] int VaultCount,
        [property: JsonPropertyName("recodedObservationCount")] int RecodedObservationCount);
}
