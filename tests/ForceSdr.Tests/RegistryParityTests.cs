using System.Text.Json;
using System.Text.Json.Serialization;
using ForceSdr.Registry;
using Xunit;

namespace ForceSdr.Tests;

public sealed class RegistryParityTests
{
    private static readonly Lazy<ParitySnapshot> Snapshot = new(LoadSnapshot);
    private readonly RegistryAccess _registryAccess = new();

    [Fact]
    public void UpstreamVersion_MatchesEmbeddedRegistryData()
    {
        Assert.Equal(EmbeddedRegistryData.UpstreamSdrVersion, Snapshot.Value.UpstreamVersion);
    }

    [Fact]
    public void Counts_MatchParitySnapshot()
    {
        ParityCounts expected = Snapshot.Value.Counts;
        MetadataRegistry raw = _registryAccess.Registry;

        Assert.Equal(expected.Types, raw.Types.Count);
        Assert.Equal(expected.Suffixes, raw.Suffixes.Count);
        Assert.Equal(expected.StrictDirectoryNames, raw.StrictDirectoryNames.Count);
        Assert.Equal(expected.ChildTypes, raw.ChildTypes.Count);
        Assert.Equal(expected.StrictFolderTypes, _registryAccess.GetStrictFolderTypes().Count);
        Assert.Equal(expected.FolderContentTypes, _registryAccess.GetFolderContentTypes().Count);
        Assert.Equal(expected.AliasTypes, _registryAccess.GetAliasTypes().Count);
        Assert.Equal(expected.EnrichmentTypes, _registryAccess.GetEnrichmentTypes().Count);
        Assert.Equal(expected.StandardValueSets, _registryAccess.StandardValueSets.FullNames.Count);
    }

    [Fact]
    public void AllTypes_MatchParitySnapshotFields()
    {
        ParitySnapshot snapshot = Snapshot.Value;

        foreach ((string id, ParityMetadataType expected) in snapshot.Types)
        {
            MetadataType actual = !string.IsNullOrEmpty(expected.AliasFor)
                ? _registryAccess.Registry.Types[id]
                : _registryAccess.GetTypeByName(id);

            AssertTypeEquals(expected, actual, $"types['{id}']");
        }
    }

    [Fact]
    public void GetTypeByName_MatchesParitySnapshotForEveryCase()
    {
        foreach (ParityByNameEntry entry in Snapshot.Value.ByName)
        {
            if (entry.Found)
            {
                MetadataType actual = _registryAccess.GetTypeByName(entry.Input);
                Assert.Equal(entry.TypeId, actual.Id);
            }
            else
            {
                var ex = Assert.Throws<MissingMetadataTypeException>(
                    () => _registryAccess.GetTypeByName(entry.Input));
                Assert.Equal(entry.Input, ex.TypeName);
                Assert.False(_registryAccess.TryGetTypeByName(entry.Input, out _));
            }
        }
    }

    [Fact]
    public void GetTypeBySuffix_MatchesParitySnapshotForEveryCase()
    {
        foreach (ParityBySuffixEntry entry in Snapshot.Value.BySuffix)
        {
            MetadataType? actual = _registryAccess.GetTypeBySuffix(entry.Input);
            Assert.Equal(entry.TypeId, actual?.Id);
        }
    }

    [Fact]
    public void GetParentType_MatchesParitySnapshotForEveryCase()
    {
        foreach (ParityParentTypeEntry entry in Snapshot.Value.ParentTypes)
        {
            MetadataType? actual = _registryAccess.GetParentType(entry.Input);
            Assert.Equal(entry.TypeId, actual?.Id);
        }
    }

    [Fact]
    public void CollectionLookups_MatchParitySnapshot()
    {
        ParitySnapshot snapshot = Snapshot.Value;

        Assert.Equal(
            snapshot.StrictFolderTypes,
            _registryAccess.GetStrictFolderTypes().Select(t => t.Id).Order(StringComparer.Ordinal));

        Assert.Equal(
            snapshot.FolderContentTypes,
            _registryAccess.GetFolderContentTypes().Select(t => t.Id).Order(StringComparer.Ordinal));

        Assert.Equal(
            snapshot.AliasTypes,
            _registryAccess.GetAliasTypes().Select(t => t.Id).Order(StringComparer.Ordinal));

        Assert.Equal(
            snapshot.EnrichmentTypes,
            _registryAccess.GetEnrichmentTypes().Select(t => t.Id).Order(StringComparer.Ordinal));

        Assert.Equal(snapshot.StandardValueSets, _registryAccess.StandardValueSets.FullNames);
    }

    [Fact]
    public void GetEnrichmentType_MatchesParitySnapshot()
    {
        foreach (ParityEnrichmentLookup entry in Snapshot.Value.EnrichmentLookups)
        {
            MetadataType? actual = _registryAccess.GetEnrichmentType(entry.TargetDirectory, entry.Directory);
            Assert.Equal(entry.TypeId, actual?.Id);
        }
    }

    [Fact]
    public void FindType_MatchesParitySnapshot()
    {
        foreach (ParityFindTypeCase entry in Snapshot.Value.FindTypeCases)
        {
            MetadataType? actual = entry.Name switch
            {
                "byDirectoryObjects" => _registryAccess.FindType(t => t.DirectoryName == "objects"),
                "byDirectoryEmailAliasRedirect" => _registryAccess.FindType(t => t.DirectoryName == "email"),
                "byAliasForEmailFolder" => _registryAccess.FindType(t => t.AliasFor == "emailfolder"),
                "bySuffixCls" => _registryAccess.FindType(t => t.Suffix == "cls"),
                "noMatch" => _registryAccess.FindType(t => t.Name == "NoSuchType"),
                _ => throw new InvalidOperationException($"Unhandled parity findType case '{entry.Name}'.")
            };

            Assert.Equal(entry.TypeId, actual?.Id);
        }
    }

    private static void AssertTypeEquals(ParityMetadataType expected, MetadataType actual, string context)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.DirectoryName, actual.DirectoryName);
        Assert.Equal(expected.InFolder, actual.InFolder);
        Assert.Equal(expected.Suffix, actual.Suffix);
        Assert.Equal(expected.MetaFileSuffix, actual.MetaFileSuffix);
        Assert.Equal(expected.StrictDirectoryName, actual.StrictDirectoryName);
        Assert.Equal(expected.VersionSeparator, actual.VersionSeparator);
        Assert.Equal(expected.IgnoreParsedFullName, actual.IgnoreParsedFullName);
        Assert.Equal(expected.FolderContentType, actual.FolderContentType);
        Assert.Equal(expected.FolderType, actual.FolderType);
        Assert.Equal(expected.IgnoreParentName, actual.IgnoreParentName);
        Assert.Equal(expected.XmlElementName, actual.XmlElementName);
        Assert.Equal(expected.LegacySuffix, actual.LegacySuffix);
        Assert.Equal(expected.UniqueIdElement, actual.UniqueIdElement);
        Assert.Equal(expected.IsAddressable, actual.IsAddressable);
        Assert.Equal(expected.UnaddressableWithoutParent, actual.UnaddressableWithoutParent);
        Assert.Equal(expected.ExcludeFromManifest, actual.ExcludeFromManifest);
        Assert.Equal(expected.SupportsWildcardAndName, actual.SupportsWildcardAndName);
        Assert.Equal(expected.SupportsPartialDelete, actual.SupportsPartialDelete);
        Assert.Equal(expected.AliasFor, actual.AliasFor);

        if (expected.Enrichment is null)
        {
            Assert.Null(actual.Enrichment);
        }
        else
        {
            Assert.NotNull(actual.Enrichment);
            Assert.Equal(expected.Enrichment.TargetType, actual.Enrichment.TargetType);
            Assert.Equal(expected.Enrichment.TargetDirectory, actual.Enrichment.TargetDirectory);
            Assert.Equal(expected.Enrichment.Directory, actual.Enrichment.Directory);
        }

        if (expected.Strategies is null)
        {
            Assert.Null(actual.Strategies);
        }
        else
        {
            Assert.NotNull(actual.Strategies);
            Assert.Equal(expected.Strategies.Adapter, actual.Strategies.Adapter);
            Assert.Equal(expected.Strategies.Transformer, actual.Strategies.Transformer);
            Assert.Equal(expected.Strategies.Decomposition, actual.Strategies.Decomposition);
            Assert.Equal(expected.Strategies.Recomposition, actual.Strategies.Recomposition);
            Assert.Equal(expected.Strategies.Transport, actual.Strategies.Transport);
        }

        string[] actualChildIds = actual.Children?.Types.Keys.Order(StringComparer.Ordinal).ToArray() ?? [];
        Assert.True(
            expected.ChildTypeIds.SequenceEqual(actualChildIds),
            $"Child type IDs mismatch for {context}.");
    }

    private static ParitySnapshot LoadSnapshot()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Snapshots", "registry.json");
        using FileStream stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<ParitySnapshot>(stream)
            ?? throw new InvalidOperationException($"Failed to deserialize '{path}'.");
    }

    private sealed record ParitySnapshot
    {
        [JsonPropertyName("upstreamVersion")]
        public required string UpstreamVersion { get; init; }

        [JsonPropertyName("counts")]
        public required ParityCounts Counts { get; init; }

        [JsonPropertyName("strictFolderTypes")]
        public required IReadOnlyList<string> StrictFolderTypes { get; init; }

        [JsonPropertyName("folderContentTypes")]
        public required IReadOnlyList<string> FolderContentTypes { get; init; }

        [JsonPropertyName("aliasTypes")]
        public required IReadOnlyList<string> AliasTypes { get; init; }

        [JsonPropertyName("enrichmentTypes")]
        public required IReadOnlyList<string> EnrichmentTypes { get; init; }

        [JsonPropertyName("enrichmentLookups")]
        public required IReadOnlyList<ParityEnrichmentLookup> EnrichmentLookups { get; init; }

        [JsonPropertyName("findTypeCases")]
        public required IReadOnlyList<ParityFindTypeCase> FindTypeCases { get; init; }

        [JsonPropertyName("standardValueSets")]
        public required IReadOnlyList<string> StandardValueSets { get; init; }

        [JsonPropertyName("types")]
        public required IReadOnlyDictionary<string, ParityMetadataType> Types { get; init; }

        [JsonPropertyName("byName")]
        public required IReadOnlyList<ParityByNameEntry> ByName { get; init; }

        [JsonPropertyName("bySuffix")]
        public required IReadOnlyList<ParityBySuffixEntry> BySuffix { get; init; }

        [JsonPropertyName("parentTypes")]
        public required IReadOnlyList<ParityParentTypeEntry> ParentTypes { get; init; }
    }

    private sealed record ParityCounts
    {
        [JsonPropertyName("types")]
        public required int Types { get; init; }

        [JsonPropertyName("suffixes")]
        public required int Suffixes { get; init; }

        [JsonPropertyName("strictDirectoryNames")]
        public required int StrictDirectoryNames { get; init; }

        [JsonPropertyName("childTypes")]
        public required int ChildTypes { get; init; }

        [JsonPropertyName("strictFolderTypes")]
        public required int StrictFolderTypes { get; init; }

        [JsonPropertyName("folderContentTypes")]
        public required int FolderContentTypes { get; init; }

        [JsonPropertyName("aliasTypes")]
        public required int AliasTypes { get; init; }

        [JsonPropertyName("enrichmentTypes")]
        public required int EnrichmentTypes { get; init; }

        [JsonPropertyName("standardValueSets")]
        public required int StandardValueSets { get; init; }
    }

    private sealed record ParityByNameEntry
    {
        [JsonPropertyName("input")]
        public required string Input { get; init; }

        [JsonPropertyName("found")]
        public required bool Found { get; init; }

        [JsonPropertyName("errorName")]
        public string? ErrorName { get; init; }

        [JsonPropertyName("typeId")]
        public string? TypeId { get; init; }
    }

    private sealed record ParityBySuffixEntry
    {
        [JsonPropertyName("input")]
        public required string Input { get; init; }

        [JsonPropertyName("typeId")]
        public string? TypeId { get; init; }
    }

    private sealed record ParityParentTypeEntry
    {
        [JsonPropertyName("input")]
        public required string Input { get; init; }

        [JsonPropertyName("typeId")]
        public string? TypeId { get; init; }
    }

    private sealed record ParityEnrichmentLookup
    {
        [JsonPropertyName("targetDirectory")]
        public required string TargetDirectory { get; init; }

        [JsonPropertyName("directory")]
        public required string Directory { get; init; }

        [JsonPropertyName("typeId")]
        public string? TypeId { get; init; }
    }

    private sealed record ParityFindTypeCase
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("typeId")]
        public string? TypeId { get; init; }
    }

    private sealed record ParityMetadataType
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
        public ParityEnrichment? Enrichment { get; init; }

        [JsonPropertyName("aliasFor")]
        public string? AliasFor { get; init; }

        [JsonPropertyName("strategies")]
        public ParityStrategies? Strategies { get; init; }

        [JsonPropertyName("childTypeIds")]
        public required IReadOnlyList<string> ChildTypeIds { get; init; }
    }

    private sealed record ParityEnrichment
    {
        [JsonPropertyName("targetType")]
        public required string TargetType { get; init; }

        [JsonPropertyName("targetDirectory")]
        public required string TargetDirectory { get; init; }

        [JsonPropertyName("directory")]
        public required string Directory { get; init; }
    }

    private sealed record ParityStrategies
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
}
