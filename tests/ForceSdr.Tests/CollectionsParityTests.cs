using System.Text.Json;
using System.Text.Json.Serialization;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class CollectionsParityTests
{
    private static readonly Lazy<CollectionsSnapshot> Snapshot = new(LoadSnapshot);
    private static readonly Lazy<string> RepoRoot = new(FindRepoRoot);

    [Fact]
    public void UpstreamVersion_MatchesEmbeddedRegistryData()
    {
        Assert.Equal(EmbeddedRegistryData.UpstreamSdrVersion, Snapshot.Value.UpstreamVersion);
    }

    [Fact]
    public void AllCollectionCases_MatchParitySnapshot()
    {
        string basicDir = Path.Combine(RepoRoot.Value, "parity", "fixtures", "resolve-basic");
        string sampleManifest = Path.Combine(RepoRoot.Value, "parity", "fixtures", "manifests", "sample-package.xml");

        foreach (CollectionCase expected in Snapshot.Value.Cases)
        {
            ComponentSet actualSet = BuildCase(expected.Name, basicDir, sampleManifest);

            Assert.Equal(expected.SourceApiVersion, actualSet.SourceApiVersion);

            List<MemberSummary> actualMembers = SummarizeMembers(actualSet);
            Assert.Equal(expected.Members.Count, actualMembers.Count);
            for (int i = 0; i < expected.Members.Count; i++)
            {
                Assert.True(
                    expected.Members[i] == actualMembers[i],
                    $"{expected.Name}[{i}]: expected {expected.Members[i]}, got {actualMembers[i]}");
            }

            Assert.Equal(expected.PackageXml, actualSet.GetPackageXml(4));

            if (expected.DestructivePreXml is not null)
            {
                Assert.Equal(expected.DestructivePreXml, actualSet.GetPackageXml(4, DestructiveChangesType.Pre));
            }

            if (expected.DestructivePostXml is not null)
            {
                Assert.Equal(expected.DestructivePostXml, actualSet.GetPackageXml(4, DestructiveChangesType.Post));
            }
        }
    }

    private static ComponentSet BuildCase(string name, string basicDir, string sampleManifest)
    {
        switch (name)
        {
            case "from-source-basic":
            {
                ComponentSet set = ComponentSet.FromSource(basicDir);
                set.SourceApiVersion = "68.0";
                return set;
            }

            case "from-source-include-custom-label":
            {
                ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
                {
                    FsPaths = [basicDir],
                    Include = new ComponentSet([new MetadataMember("Alpha_Banner", "CustomLabel")])
                });
                set.SourceApiVersion = "68.0";
                return set;
            }

            case "from-source-include-custom-field-and-wildcard":
            {
                ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
                {
                    FsPaths = [basicDir],
                    Include = new ComponentSet(
                    [
                        new MetadataMember("Invoice__c.Amount__c", "CustomField"),
                        new MetadataMember("*", "ApexClass"),
                        new MetadataMember("Contact-Contact Layout (Active)", "Layout")
                    ])
                });
                set.SourceApiVersion = "68.0";
                return set;
            }

            case "from-manifest-only":
                return ComponentSet.FromManifest(sampleManifest);

            case "from-manifest-with-source":
                return ComponentSet.FromManifest(new FromManifestOptions
                {
                    ManifestPath = sampleManifest,
                    ResolveSourcePaths = [basicDir]
                });

            case "destructive-changes":
            {
                var reg = new RegistryAccess();
                var set = new ComponentSet(reg) { SourceApiVersion = "68.0" };
                set.Add(new SourceComponent("AccountService", reg.GetTypeByName("ApexClass")));
                set.Add(new SourceComponent("Old_Flow", reg.GetTypeByName("Flow")), DestructiveChangesType.Pre);
                set.Add(new SourceComponent("LegacyHelper", reg.GetTypeByName("ApexClass")), DestructiveChangesType.Post);
                return set;
            }

            default:
                throw new InvalidOperationException($"Unhandled collections parity case '{name}'.");
        }
    }

    private static List<MemberSummary> SummarizeMembers(ComponentSet set) =>
        set.Select(c => new MemberSummary
            {
                TypeId = c.Type.Id,
                TypeName = c.Type.Name,
                FullName = c.FullName,
                IsSource = c is SourceComponent sc && (!string.IsNullOrEmpty(sc.Xml) || !string.IsNullOrEmpty(sc.Content))
            })
            .OrderBy(m => m.TypeId, StringComparer.Ordinal)
            .ThenBy(m => m.FullName, StringComparer.Ordinal)
            .ThenBy(m => m.IsSource ? 1 : 0)
            .ToList();

    private static CollectionsSnapshot LoadSnapshot()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Snapshots", "collections.json");
        using FileStream stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<CollectionsSnapshot>(stream)
            ?? throw new InvalidOperationException($"Failed to deserialize '{path}'.");
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "ForceSdr.sln")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir);
        }

        throw new InvalidOperationException("Could not locate ForceSdr.sln from test base directory.");
    }

    private sealed record CollectionsSnapshot
    {
        [JsonPropertyName("upstreamVersion")]
        public required string UpstreamVersion { get; init; }

        [JsonPropertyName("cases")]
        public required IReadOnlyList<CollectionCase> Cases { get; init; }
    }

    private sealed record CollectionCase
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("sourceApiVersion")]
        public string? SourceApiVersion { get; init; }

        [JsonPropertyName("members")]
        public required IReadOnlyList<MemberSummary> Members { get; init; }

        [JsonPropertyName("packageXml")]
        public required string PackageXml { get; init; }

        [JsonPropertyName("destructivePreXml")]
        public string? DestructivePreXml { get; init; }

        [JsonPropertyName("destructivePostXml")]
        public string? DestructivePostXml { get; init; }
    }

    private sealed record MemberSummary
    {
        [JsonPropertyName("typeId")]
        public required string TypeId { get; init; }

        [JsonPropertyName("typeName")]
        public required string TypeName { get; init; }

        [JsonPropertyName("fullName")]
        public required string FullName { get; init; }

        [JsonPropertyName("isSource")]
        public required bool IsSource { get; init; }
    }
}
