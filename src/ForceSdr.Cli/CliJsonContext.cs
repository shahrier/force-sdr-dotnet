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

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(CliErrorDto))]
[JsonSerializable(typeof(CliVersionDto))]
[JsonSerializable(typeof(CliMetadataTypeDto))]
[JsonSerializable(typeof(CliStandardValueSetsDto))]
[JsonSerializable(typeof(CliResolveResultDto))]
[JsonSerializable(typeof(CliManifestParseResultDto))]
internal sealed partial class CliJsonContext : JsonSerializerContext
{
}
