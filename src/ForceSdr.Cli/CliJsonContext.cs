using System.Text.Json;
using System.Text.Json.Serialization;

namespace ForceSdr.Cli;

internal sealed record CliErrorDto(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("type")] string Type);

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
    [property: JsonPropertyName("name")] string Name);

internal sealed record CliRegistrySuffixParams(
    [property: JsonPropertyName("suffix")] string Suffix);

internal sealed record CliResolveParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("useForceIgnore")] bool? UseForceIgnore,
    [property: JsonPropertyName("expandChildren")] bool? ExpandChildren,
    [property: JsonPropertyName("relativeTo")] string? RelativeTo);

internal sealed record CliIncludeMemberDto(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("fullName")] string FullName);

internal sealed record CliManifestGenerateParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("useForceIgnore")] bool? UseForceIgnore,
    [property: JsonPropertyName("include")] IReadOnlyList<CliIncludeMemberDto>? Include);

internal sealed record CliManifestParseParams(
    [property: JsonPropertyName("path")] string Path);

internal sealed record CliConvertParams(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("outputDir")] string? OutputDir,
    [property: JsonPropertyName("outputZip")] string? OutputZip,
    [property: JsonPropertyName("returnZipBase64")] bool? ReturnZipBase64,
    [property: JsonPropertyName("apiVersion")] string? ApiVersion,
    [property: JsonPropertyName("useForceIgnore")] bool? UseForceIgnore,
    [property: JsonPropertyName("include")] IReadOnlyList<CliIncludeMemberDto>? Include);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(CliErrorDto))]
[JsonSerializable(typeof(CliVersionDto))]
[JsonSerializable(typeof(CliMetadataTypeDto))]
[JsonSerializable(typeof(CliStandardValueSetsDto))]
[JsonSerializable(typeof(CliResolveResultDto))]
[JsonSerializable(typeof(CliManifestParseResultDto))]
[JsonSerializable(typeof(CliManifestGenerateResultDto))]
[JsonSerializable(typeof(CliConvertResultDto))]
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
[JsonSerializable(typeof(CliShutdownResultDto))]
[JsonSerializable(typeof(CliRpcRequestDto))]
[JsonSerializable(typeof(CliRpcResponseDto))]
[JsonSerializable(typeof(CliRegistryLookupParams))]
[JsonSerializable(typeof(CliRegistrySuffixParams))]
[JsonSerializable(typeof(CliResolveParams))]
[JsonSerializable(typeof(CliManifestGenerateParams))]
[JsonSerializable(typeof(CliManifestParseParams))]
[JsonSerializable(typeof(CliConvertParams))]
internal sealed partial class CliNdjsonContext : JsonSerializerContext
{
}
