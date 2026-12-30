using System.Text.Json.Serialization;

namespace ForceSdr.Registry;

/// <summary>
/// Metadata type definition in the registry.
/// Mirrors <c>MetadataType</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MetadataType
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("directoryName")]
    public required string DirectoryName { get; init; }

    [JsonPropertyName("inFolder")]
    public bool? InFolder { get; init; }

    [JsonPropertyName("suffix")]
    public string? Suffix { get; init; }

    [JsonPropertyName("metaFileSuffix")]
    public string? MetaFileSuffix { get; init; }

    [JsonPropertyName("strictDirectoryName")]
    public bool? StrictDirectoryName { get; init; }

    [JsonPropertyName("versionSeparator")]
    public string? VersionSeparator { get; init; }

    [JsonPropertyName("ignoreParsedFullName")]
    public bool? IgnoreParsedFullName { get; init; }

    [JsonPropertyName("folderContentType")]
    public string? FolderContentType { get; init; }

    [JsonPropertyName("folderType")]
    public string? FolderType { get; init; }

    [JsonPropertyName("ignoreParentName")]
    public bool? IgnoreParentName { get; init; }

    [JsonPropertyName("xmlElementName")]
    public string? XmlElementName { get; init; }

    [JsonPropertyName("legacySuffix")]
    public string? LegacySuffix { get; init; }

    [JsonPropertyName("uniqueIdElement")]
    public string? UniqueIdElement { get; init; }

    [JsonPropertyName("isAddressable")]
    public bool? IsAddressable { get; init; }

    [JsonPropertyName("unaddressableWithoutParent")]
    public bool? UnaddressableWithoutParent { get; init; }

    [JsonPropertyName("excludeFromManifest")]
    public bool? ExcludeFromManifest { get; init; }

    [JsonPropertyName("supportsWildcardAndName")]
    public bool? SupportsWildcardAndName { get; init; }

    [JsonPropertyName("supportsPartialDelete")]
    public bool? SupportsPartialDelete { get; init; }

    [JsonPropertyName("enrichment")]
    public MetadataEnrichment? Enrichment { get; init; }

    [JsonPropertyName("aliasFor")]
    public string? AliasFor { get; init; }

    [JsonPropertyName("children")]
    public MetadataTypeChildren? Children { get; init; }

    [JsonPropertyName("strategies")]
    public MetadataStrategies? Strategies { get; init; }
}

/// <summary>
/// Configuration for resolving, converting, and transporting components of a metadata type.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MetadataStrategies
{
    [JsonPropertyName("adapter")]
    public required string Adapter { get; init; }

    [JsonPropertyName("transformer")]
    public string? Transformer { get; init; }

    [JsonPropertyName("decomposition")]
    public string? Decomposition { get; init; }

    [JsonPropertyName("recomposition")]
    public string? Recomposition { get; init; }

    [JsonPropertyName("transport")]
    public string? Transport { get; init; }
}

/// <summary>
/// Type definitions and lookup maps for child types of a parent metadata type.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MetadataTypeChildren
{
    [JsonPropertyName("types")]
    public required IReadOnlyDictionary<string, MetadataType> Types { get; init; }

    [JsonPropertyName("suffixes")]
    public required IReadOnlyDictionary<string, string> Suffixes { get; init; }

    [JsonPropertyName("directories")]
    public IReadOnlyDictionary<string, string>? Directories { get; init; }
}

/// <summary>
/// Metadata describing an enrichment type attached to a target metadata type's component.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MetadataEnrichment
{
    [JsonPropertyName("targetType")]
    public required string TargetType { get; init; }

    [JsonPropertyName("targetDirectory")]
    public required string TargetDirectory { get; init; }

    [JsonPropertyName("directory")]
    public required string Directory { get; init; }
}
