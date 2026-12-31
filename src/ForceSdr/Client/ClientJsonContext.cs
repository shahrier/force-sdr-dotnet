using System.Text.Json.Serialization;

namespace ForceSdr.Client;

internal sealed record RestDeployOptionsDto(
    bool? AllowMissingFiles,
    bool? AutoUpdatePackage,
    bool? CheckOnly,
    bool? IgnoreWarnings,
    bool? PerformRetrieve,
    bool? PurgeOnDelete,
    bool? RollbackOnError,
    IReadOnlyList<string>? RunTests,
    bool? SinglePackage,
    string? TestLevel);

internal sealed record RestDeployRequestPayload(RestDeployOptionsDto DeployOptions);

internal sealed record RestQuickDeployRequestDto(string ValidatedDeployRequestId);

internal sealed record RestAsyncResultDto(
    string? Id,
    bool? Done,
    string? State,
    string? Status,
    string? Message,
    string? StatusCode);

internal sealed record RestErrorItemDto(
    string? ErrorCode,
    string? Message);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(RestDeployRequestPayload))]
[JsonSerializable(typeof(RestDeployOptionsDto))]
[JsonSerializable(typeof(RestQuickDeployRequestDto))]
[JsonSerializable(typeof(RestAsyncResultDto))]
[JsonSerializable(typeof(RestErrorItemDto[]))]
internal sealed partial class ClientJsonContext : JsonSerializerContext
{
}
