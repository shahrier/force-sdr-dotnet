using System.Text.Json;
using System.Text.Json.Serialization;

namespace ForceSdr.Cli;

internal sealed record CliErrorDto(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("errorCode")] string? ErrorCode = null);

internal sealed record CliVersionDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("upstreamSdrVersion")] string UpstreamSdrVersion,
    [property: JsonPropertyName("defaultApiVersion")] string DefaultApiVersion);

internal sealed record CliStrategiesDto(
    [property: JsonPropertyName("adapter")] string Adapter,
    [property: JsonPropertyName("transformer")] string? Transformer,
    [property: JsonPropertyName("decomposition")] string? Decomposition,
    [property: JsonPropertyName("recomposition")] string? Recomposition,
    [property: JsonPropertyName("transport")] string? Transport);

internal sealed record CliMetadataTypeDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("directoryName")] string DirectoryName,
    [property: JsonPropertyName("suffix")] string? Suffix,
    [property: JsonPropertyName("legacySuffix")] string? LegacySuffix,
    [property: JsonPropertyName("metaFileSuffix")] string? MetaFileSuffix,
    [property: JsonPropertyName("inFolder")] bool? InFolder,
    [property: JsonPropertyName("strictDirectoryName")] bool? StrictDirectoryName,
    [property: JsonPropertyName("ignoreParsedFullName")] bool? IgnoreParsedFullName,
    [property: JsonPropertyName("ignoreParentName")] bool? IgnoreParentName,
    [property: JsonPropertyName("isAddressable")] bool? IsAddressable,
    [property: JsonPropertyName("folderType")] string? FolderType,
    [property: JsonPropertyName("folderContentType")] string? FolderContentType,
    [property: JsonPropertyName("aliasFor")] string? AliasFor,
    [property: JsonPropertyName("strategies")] CliStrategiesDto? Strategies,
    [property: JsonPropertyName("childTypeIds")] IReadOnlyList<string> ChildTypeIds);

internal sealed record CliStandardValueSetsDto(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("fullnames")] IReadOnlyList<string> FullNames);

internal sealed record CliComponentDto(
    [property: JsonPropertyName("typeId")] string TypeId,
    [property: JsonPropertyName("typeName")] string TypeName,
    [property: JsonPropertyName("directoryName")] string DirectoryName,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("fullName")] string FullName,
    [property: JsonPropertyName("isAddressable")] bool IsAddressable,
    [property: JsonPropertyName("xml")] string? Xml,
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("parentFullName")] string? ParentFullName,
    [property: JsonPropertyName("walkContent")] IReadOnlyList<string> WalkContent,
    [property: JsonPropertyName("children")] IReadOnlyList<CliComponentDto> Children);

internal sealed record CliResolveResultDto(
    [property: JsonPropertyName("root")] string Root,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("components")] IReadOnlyList<CliComponentDto> Components);

internal sealed record CliManifestMemberDto(
    [property: JsonPropertyName("typeId")] string TypeId,
    [property: JsonPropertyName("typeName")] string TypeName,
    [property: JsonPropertyName("fullName")] string FullName);

internal sealed record CliManifestParseResultDto(
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("fullName")] string? FullName,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("components")] IReadOnlyList<CliManifestMemberDto> Components);

internal sealed record CliManifestGenerateResultDto(
    [property: JsonPropertyName("apiVersion")] string ApiVersion,
    [property: JsonPropertyName("xml")] string Xml);

internal sealed record CliConvertResultDto(
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("outputType")] string OutputType,
    [property: JsonPropertyName("packagePath")] string? PackagePath,
    [property: JsonPropertyName("componentCount")] int ComponentCount,
    [property: JsonPropertyName("fileCount")] int FileCount,
    [property: JsonPropertyName("entries")] IReadOnlyList<string> Entries,
    [property: JsonPropertyName("zipBase64")] string? ZipBase64);

internal sealed record CliFilePropertiesDto(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("fullName")] string FullName,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("createdDate")] string CreatedDate,
    [property: JsonPropertyName("lastModifiedDate")] string LastModifiedDate,
    [property: JsonPropertyName("manageableState")] string? ManageableState,
    [property: JsonPropertyName("namespacePrefix")] string? NamespacePrefix,
    [property: JsonPropertyName("createdById")] string CreatedById,
    [property: JsonPropertyName("createdByName")] string CreatedByName,
    [property: JsonPropertyName("lastModifiedById")] string LastModifiedById,
    [property: JsonPropertyName("lastModifiedByName")] string LastModifiedByName);

internal sealed record CliRetrieveMessageDto(
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("problem")] string Problem);

internal sealed record CliDeployFailureDto(
    [property: JsonPropertyName("componentType")] string? ComponentType,
    [property: JsonPropertyName("fullName")] string FullName,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("problem")] string? Problem,
    [property: JsonPropertyName("problemType")] string? ProblemType,
    [property: JsonPropertyName("lineNumber")] int? LineNumber,
    [property: JsonPropertyName("columnNumber")] int? ColumnNumber);

internal sealed record CliTestFailureDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("methodName")] string? MethodName,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("stackTrace")] string? StackTrace,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("time")] double Time);

internal sealed record CliClientListResultDto(
    [property: JsonPropertyName("apiVersion")] string ApiVersion,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("items")] IReadOnlyList<CliFilePropertiesDto> Items);

internal sealed record CliFileResponseDto(
    [property: JsonPropertyName("fullName")] string FullName,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("filePath")] string? FilePath,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("problemType")] string? ProblemType,
    [property: JsonPropertyName("lineNumber")] int? LineNumber,
    [property: JsonPropertyName("columnNumber")] int? ColumnNumber);

internal sealed record CliDiagnosticDto(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("problemType")] string ProblemType,
    [property: JsonPropertyName("filePath")] string? FilePath,
    [property: JsonPropertyName("lineNumber")] int? LineNumber,
    [property: JsonPropertyName("columnNumber")] int? ColumnNumber);

internal sealed record CliClientDeployResultDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("done")] bool Done,
    [property: JsonPropertyName("checkOnly")] bool CheckOnly,
    [property: JsonPropertyName("usedRest")] bool UsedRest,
    [property: JsonPropertyName("numberComponentsDeployed")] int NumberComponentsDeployed,
    [property: JsonPropertyName("numberComponentsTotal")] int NumberComponentsTotal,
    [property: JsonPropertyName("numberComponentErrors")] int NumberComponentErrors,
    [property: JsonPropertyName("numberTestsCompleted")] int NumberTestsCompleted,
    [property: JsonPropertyName("numberTestsTotal")] int NumberTestsTotal,
    [property: JsonPropertyName("numberTestErrors")] int NumberTestErrors,
    [property: JsonPropertyName("errorMessage")] string? ErrorMessage,
    [property: JsonPropertyName("fileResponses")] IReadOnlyList<CliFileResponseDto> FileResponses,
    [property: JsonPropertyName("diagnostics")] IReadOnlyList<CliDiagnosticDto> Diagnostics,
    [property: JsonPropertyName("componentFailures")] IReadOnlyList<CliDeployFailureDto> ComponentFailures,
    [property: JsonPropertyName("testFailures")] IReadOnlyList<CliTestFailureDto> TestFailures);

internal sealed record CliClientRetrieveResultDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("done")] bool Done,
    [property: JsonPropertyName("outputDirectory")] string? OutputDirectory,
    [property: JsonPropertyName("zipSize")] int ZipSize,
    [property: JsonPropertyName("writtenFiles")] IReadOnlyList<string> WrittenFiles,
    [property: JsonPropertyName("fileResponses")] IReadOnlyList<CliFileResponseDto> FileResponses,
    [property: JsonPropertyName("errorMessage")] string? ErrorMessage,
    [property: JsonPropertyName("errorStatusCode")] string? ErrorStatusCode,
    [property: JsonPropertyName("messages")] IReadOnlyList<CliRetrieveMessageDto> Messages,
    [property: JsonPropertyName("fileProperties")] IReadOnlyList<CliFilePropertiesDto> FileProperties);

internal sealed record CliClientCancelDeployResultDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("done")] bool Done);

internal sealed record CliShutdownResultDto(
    [property: JsonPropertyName("bye")] bool Bye);

// stdio JSON-RPC envelope & parameter DTOs
internal sealed record CliRpcRequestDto(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("params")] JsonElement? Params);

internal sealed record CliRpcResponseDto(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("result")] JsonElement? Result,
    [property: JsonPropertyName("error")] CliErrorDto? Error);

internal sealed record CliRegistryLookupParams(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets);

internal sealed record CliRegistrySuffixParams(
    [property: JsonPropertyName("suffix")] string Suffix,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets);

internal sealed record CliResolveParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("useForceIgnore")] bool? UseForceIgnore,
    [property: JsonPropertyName("expandChildren")] bool? ExpandChildren,
    [property: JsonPropertyName("relativeTo")] string? RelativeTo,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets);

internal sealed record CliIncludeMemberDto(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("fullName")] string FullName);

internal sealed record CliManifestGenerateParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("useForceIgnore")] bool? UseForceIgnore,
    [property: JsonPropertyName("include")] IReadOnlyList<CliIncludeMemberDto>? Include,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets);

internal sealed record CliManifestParseParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets);

internal sealed record CliConvertParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("outputDir")] string? OutputDir,
    [property: JsonPropertyName("outputZip")] string? OutputZip,
    [property: JsonPropertyName("returnZipBase64")] bool? ReturnZipBase64,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("useForceIgnore")] bool? UseForceIgnore,
    [property: JsonPropertyName("include")] IReadOnlyList<CliIncludeMemberDto>? Include,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets);

internal sealed record CliListQueryDto(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("folder")] string? Folder);

internal sealed record CliClientListParams(
    [property: JsonPropertyName("queries")] IReadOnlyList<CliListQueryDto> Queries,
    [property: JsonPropertyName("instanceUrl")] string? InstanceUrl,
    [property: JsonPropertyName("accessToken")] string? AccessToken,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets);

internal sealed record CliClientDeployParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("instanceUrl")] string? InstanceUrl,
    [property: JsonPropertyName("accessToken")] string? AccessToken,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("checkOnly")] bool? CheckOnly,
    [property: JsonPropertyName("useRest")] bool? UseRest,
    [property: JsonPropertyName("testLevel")] string? TestLevel,
    [property: JsonPropertyName("runTests")] IReadOnlyList<string>? RunTests,
    [property: JsonPropertyName("ignoreWarnings")] bool? IgnoreWarnings,
    [property: JsonPropertyName("rollbackOnError")] bool? RollbackOnError,
    [property: JsonPropertyName("useForceIgnore")] bool? UseForceIgnore,
    [property: JsonPropertyName("include")] IReadOnlyList<CliIncludeMemberDto>? Include,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets,
    [property: JsonPropertyName("pollIntervalMs")] int? PollIntervalMs,
    [property: JsonPropertyName("timeoutSeconds")] int? TimeoutSeconds);

internal sealed record CliClientQuickDeployParams(
    [property: JsonPropertyName("validationId")] string ValidationId,
    [property: JsonPropertyName("useRest")] bool? UseRest,
    [property: JsonPropertyName("instanceUrl")] string? InstanceUrl,
    [property: JsonPropertyName("accessToken")] string? AccessToken,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("pollIntervalMs")] int? PollIntervalMs,
    [property: JsonPropertyName("timeoutSeconds")] int? TimeoutSeconds);

internal sealed record CliClientCancelDeployParams(
    [property: JsonPropertyName("deployId")] string DeployId,
    [property: JsonPropertyName("instanceUrl")] string? InstanceUrl,
    [property: JsonPropertyName("accessToken")] string? AccessToken,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion);

internal sealed record CliClientRetrieveParams(
    [property: JsonPropertyName("outputDir")] string OutputDir,
    [property: JsonPropertyName("sourcePath")] string? SourcePath,
    [property: JsonPropertyName("include")] IReadOnlyList<CliIncludeMemberDto>? Include,
    [property: JsonPropertyName("format")] string? Format,
    [property: JsonPropertyName("merge")] bool? Merge,
    [property: JsonPropertyName("instanceUrl")] string? InstanceUrl,
    [property: JsonPropertyName("accessToken")] string? AccessToken,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("presets")] IReadOnlyList<string>? Presets,
    [property: JsonPropertyName("pollIntervalMs")] int? PollIntervalMs,
    [property: JsonPropertyName("timeoutSeconds")] int? TimeoutSeconds);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(CliErrorDto))]
[JsonSerializable(typeof(CliVersionDto))]
[JsonSerializable(typeof(CliMetadataTypeDto))]
[JsonSerializable(typeof(CliStandardValueSetsDto))]
[JsonSerializable(typeof(CliResolveResultDto))]
[JsonSerializable(typeof(CliManifestParseResultDto))]
[JsonSerializable(typeof(CliManifestGenerateResultDto))]
[JsonSerializable(typeof(CliConvertResultDto))]
[JsonSerializable(typeof(CliClientListResultDto))]
[JsonSerializable(typeof(CliClientDeployResultDto))]
[JsonSerializable(typeof(CliClientCancelDeployResultDto))]
[JsonSerializable(typeof(CliClientRetrieveResultDto))]
[JsonSerializable(typeof(CliRetrieveMessageDto))]
[JsonSerializable(typeof(CliDeployFailureDto))]
[JsonSerializable(typeof(CliTestFailureDto))]
[JsonSerializable(typeof(CliShutdownResultDto))]
internal sealed partial class CliJsonContext : JsonSerializerContext
{
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(CliErrorDto))]
[JsonSerializable(typeof(CliVersionDto))]
[JsonSerializable(typeof(CliMetadataTypeDto))]
[JsonSerializable(typeof(CliStandardValueSetsDto))]
[JsonSerializable(typeof(CliResolveResultDto))]
[JsonSerializable(typeof(CliManifestParseResultDto))]
[JsonSerializable(typeof(CliManifestGenerateResultDto))]
[JsonSerializable(typeof(CliConvertResultDto))]
[JsonSerializable(typeof(CliClientListResultDto))]
[JsonSerializable(typeof(CliClientDeployResultDto))]
[JsonSerializable(typeof(CliClientCancelDeployResultDto))]
[JsonSerializable(typeof(CliClientRetrieveResultDto))]
[JsonSerializable(typeof(CliRetrieveMessageDto))]
[JsonSerializable(typeof(CliDeployFailureDto))]
[JsonSerializable(typeof(CliTestFailureDto))]
[JsonSerializable(typeof(CliShutdownResultDto))]
[JsonSerializable(typeof(CliRpcRequestDto))]
[JsonSerializable(typeof(CliRpcResponseDto))]
[JsonSerializable(typeof(CliRegistryLookupParams))]
[JsonSerializable(typeof(CliRegistrySuffixParams))]
[JsonSerializable(typeof(CliResolveParams))]
[JsonSerializable(typeof(CliManifestGenerateParams))]
[JsonSerializable(typeof(CliManifestParseParams))]
[JsonSerializable(typeof(CliConvertParams))]
[JsonSerializable(typeof(CliClientListParams))]
[JsonSerializable(typeof(CliClientDeployParams))]
[JsonSerializable(typeof(CliClientQuickDeployParams))]
[JsonSerializable(typeof(CliClientCancelDeployParams))]
[JsonSerializable(typeof(CliClientRetrieveParams))]
internal sealed partial class CliNdjsonContext : JsonSerializerContext
{
}
