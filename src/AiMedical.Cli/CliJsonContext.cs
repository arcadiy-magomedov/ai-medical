using System.Text.Json.Serialization;

namespace AiMedical.Cli;

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(CliWireContracts.CliErrorEnvelopeDto))]
[JsonSerializable(typeof(CliWireContracts.UserCreateJsonResponseDto))]
[JsonSerializable(typeof(CliWireContracts.UserListJsonResponseDto))]
[JsonSerializable(typeof(CliWireContracts.InviteRegenerateJsonResponseDto))]
[JsonSerializable(typeof(CliWireContracts.UserRevokeJsonResponseDto))]
[JsonSerializable(typeof(CliWireContracts.DoctorJsonResponseDto))]
[JsonSerializable(typeof(CliWireContracts.VocabularyVerifyJsonResponseDto))]
[JsonSerializable(typeof(CliWireContracts.RecodeJsonResponseDto))]
[JsonSerializable(typeof(CliWireContracts.TelemetrySummaryJsonResponseDto))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
