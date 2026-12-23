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

    internal sealed record LatencyPercentilesDto(
        [property: JsonPropertyName("count")] int Count,
        [property: JsonPropertyName("p50Ms")] double P50Ms,
        [property: JsonPropertyName("p95Ms")] double P95Ms);

    internal sealed record LlmStageTelemetryItemDto(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("calls")] int Calls,
        [property: JsonPropertyName("succeededCalls")] int SucceededCalls,
        [property: JsonPropertyName("failedCalls")] int FailedCalls,
        [property: JsonPropertyName("schemaFallbackCalls")] int SchemaFallbackCalls,
        [property: JsonPropertyName("p50Ms")] double P50Ms,
        [property: JsonPropertyName("p95Ms")] double P95Ms);

    internal sealed record IngestionRouteTelemetryItemDto(
        [property: JsonPropertyName("route")] string Route,
        [property: JsonPropertyName("mimeType")] string MimeType,
        [property: JsonPropertyName("count")] int Count,
        [property: JsonPropertyName("p50Ms")] double P50Ms,
        [property: JsonPropertyName("p95Ms")] double P95Ms);

    internal sealed record IdentityGuardBranchItemDto(
        [property: JsonPropertyName("branch")] string Branch,
        [property: JsonPropertyName("count")] int Count);

    internal sealed record HitlExtractionsSummaryDto(
        [property: JsonPropertyName("staged")] int Staged,
        [property: JsonPropertyName("confirmed")] int Confirmed,
        [property: JsonPropertyName("discarded")] int Discarded);

    internal sealed record GateQualitySummaryDto(
        [property: JsonPropertyName("totalEvaluatedTurns")] int TotalEvaluatedTurns,
        [property: JsonPropertyName("emergencyShortCircuitCount")] int EmergencyShortCircuitCount,
        [property: JsonPropertyName("approvedFirstPassCount")] int ApprovedFirstPassCount,
        [property: JsonPropertyName("approvedAfterRevisionCount")] int ApprovedAfterRevisionCount,
        [property: JsonPropertyName("deterministicFallbackCount")] int DeterministicFallbackCount,
        [property: JsonPropertyName("firstPassApprovalRate")] double FirstPassApprovalRate,
        [property: JsonPropertyName("revisionRecoveryRate")] double RevisionRecoveryRate,
        [property: JsonPropertyName("fallbackRate")] double FallbackRate,
        [property: JsonPropertyName("meanClaimGroundingRatio")] double MeanClaimGroundingRatio);

    internal sealed record DefectCodeSummaryItemDto(
        [property: JsonPropertyName("defectCode")] string DefectCode,
        [property: JsonPropertyName("gate")] string Gate,
        [property: JsonPropertyName("count")] int Count);

    internal sealed record ToolReliabilityItemDto(
        [property: JsonPropertyName("toolName")] string ToolName,
        [property: JsonPropertyName("executions")] int Executions,
        [property: JsonPropertyName("successCount")] int SuccessCount,
        [property: JsonPropertyName("failureCount")] int FailureCount,
        [property: JsonPropertyName("emptyResultCount")] int EmptyResultCount,
        [property: JsonPropertyName("successRate")] double SuccessRate,
        [property: JsonPropertyName("emptyResultRate")] double EmptyResultRate,
        [property: JsonPropertyName("p50Ms")] double P50Ms,
        [property: JsonPropertyName("p95Ms")] double P95Ms);

    internal sealed record TelemetrySummaryJsonResponseDto(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("windowHours")] int WindowHours,
        [property: JsonPropertyName("sinceUtc")] string SinceUtc,
        [property: JsonPropertyName("generatedAtUtc")] string GeneratedAtUtc,
        [property: JsonPropertyName("totalEvents")] int TotalEvents,
        [property: JsonPropertyName("telegramUpdatesTotal")] int TelegramUpdatesTotal,
        [property: JsonPropertyName("turnGateWaitMs")] LatencyPercentilesDto TurnGateWaitMs,
        [property: JsonPropertyName("turnLatencyMs")] LatencyPercentilesDto TurnLatencyMs,
        [property: JsonPropertyName("firstReplyMsByRoute")] IReadOnlyDictionary<string, LatencyPercentilesDto> FirstReplyMsByRoute,
        [property: JsonPropertyName("ingestionLatencyMs")] LatencyPercentilesDto IngestionLatencyMs,
        [property: JsonPropertyName("llmStageLatencyMs")] LatencyPercentilesDto LlmStageLatencyMs,
        [property: JsonPropertyName("llmStages")] IReadOnlyList<LlmStageTelemetryItemDto> LlmStages,
        [property: JsonPropertyName("ingestionRoutes")] IReadOnlyList<IngestionRouteTelemetryItemDto> IngestionRoutes,
        [property: JsonPropertyName("identityGuardBranches")] IReadOnlyList<IdentityGuardBranchItemDto> IdentityGuardBranches,
        [property: JsonPropertyName("hitlExtractions")] HitlExtractionsSummaryDto HitlExtractions,
        [property: JsonPropertyName("clinicalGate")] GateQualitySummaryDto ClinicalGate,
        [property: JsonPropertyName("topDefectCodes")] IReadOnlyList<DefectCodeSummaryItemDto> TopDefectCodes,
        [property: JsonPropertyName("tools")] IReadOnlyList<ToolReliabilityItemDto> Tools);
}
