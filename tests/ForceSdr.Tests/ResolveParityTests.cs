using System.Text.Json;
using System.Text.Json.Serialization;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class ResolveParityTests
{
    private static readonly Lazy<ResolveSnapshot> Snapshot = new(LoadSnapshot);
    private static readonly Lazy<string> RepoRoot = new(FindRepoRoot);

    [Fact]
    public void UpstreamVersion_MatchesEmbeddedRegistryData()
    {
        Assert.Equal(EmbeddedRegistryData.UpstreamSdrVersion, Snapshot.Value.UpstreamVersion);
    }

    [Fact]
    public void AllResolveCases_MatchParitySnapshot()
    {
        foreach (ResolveCase expectedCase in Snapshot.Value.Cases)
        {
            string baseDir = Path.Combine(RepoRoot.Value, "parity", "fixtures", expectedCase.Fixture);
            string targetPath = expectedCase.Target == "."
                ? baseDir
                : Path.Combine(baseDir, expectedCase.Target.Replace('/', Path.DirectorySeparatorChar));

            Func<SourceComponent, bool>? filter = null;
            if (expectedCase.Filter is { Count: > 0 })
            {
                var allowed = new HashSet<(string TypeName, string FullName)>(
                    expectedCase.Filter.Select(f => (f.Type, f.FullName)));
                filter = component => allowed.Contains((component.Type.Name, component.FullName));
            }

            var resolver = new MetadataResolver(useFsForceIgnore: expectedCase.UseFsForceIgnore);
            List<NormalizedComponent> actual = resolver
                .GetComponentsFromPath(targetPath, filter)
                .Select(c => Normalize(c, baseDir, includeChildren: true))
                .OrderBy(c => c.TypeId, StringComparer.Ordinal)
                .ThenBy(c => c.FullName, StringComparer.Ordinal)
                .ThenBy(c => c.Xml ?? string.Empty, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(expectedCase.Components.Count, actual.Count);
            for (int i = 0; i < expectedCase.Components.Count; i++)
            {
                AssertComponentEquals(expectedCase.Components[i], actual[i], $"{expectedCase.Name}[{i}]");
            }
        }
    }

    private static void AssertComponentEquals(
        NormalizedComponent expected,
        NormalizedComponent actual,
        string context)
    {
        Assert.True(expected.TypeId == actual.TypeId, $"{context}: typeId expected '{expected.TypeId}', got '{actual.TypeId}'");
        Assert.Equal(expected.TypeName, actual.TypeName);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.FullName, actual.FullName);
        Assert.Equal(expected.IsAddressable, actual.IsAddressable);
        Assert.Equal(expected.Xml, actual.Xml);
        Assert.Equal(expected.Content, actual.Content);
        Assert.Equal(expected.ParentFullName, actual.ParentFullName);
        Assert.Equal(expected.WalkContent, actual.WalkContent);
        Assert.Equal(expected.Children.Count, actual.Children.Count);

        for (int i = 0; i < expected.Children.Count; i++)
        {
            AssertComponentEquals(expected.Children[i], actual.Children[i], $"{context}.children[{i}]");
        }
    }

    private static NormalizedComponent Normalize(SourceComponent component, string baseDir, bool includeChildren)
    {
        List<NormalizedComponent> children = includeChildren
            ? component.GetChildren()
                .Select(c => Normalize(c, baseDir, includeChildren: false))
                .OrderBy(c => c.TypeId, StringComparer.Ordinal)
                .ThenBy(c => c.FullName, StringComparer.Ordinal)
                .ThenBy(c => c.Xml ?? string.Empty, StringComparer.Ordinal)
                .ToList()
            : [];

        return new NormalizedComponent
        {
            TypeId = component.Type.Id,
            TypeName = component.Type.Name,
            Name = component.Name,
            FullName = component.FullName,
            IsAddressable = component.IsAddressable,
            Xml = ToRelPosix(baseDir, component.Xml),
            Content = ToRelPosix(baseDir, component.Content),
            ParentFullName = component.Parent?.FullName,
            WalkContent = component.WalkContent()
                .Select(p => ToRelPosix(baseDir, p)!)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList(),
            Children = children
        };
    }

    private static string? ToRelPosix(string baseDir, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        return Path.GetRelativePath(baseDir, path).Replace('\\', '/');
    }

    private static ResolveSnapshot LoadSnapshot()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Snapshots", "resolve.json");
        using FileStream stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<ResolveSnapshot>(stream)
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

    private sealed record ResolveSnapshot
    {
        [JsonPropertyName("upstreamVersion")]
        public required string UpstreamVersion { get; init; }

        [JsonPropertyName("cases")]
        public required IReadOnlyList<ResolveCase> Cases { get; init; }
    }

    private sealed record ResolveCase
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("fixture")]
        public required string Fixture { get; init; }

        [JsonPropertyName("target")]
        public required string Target { get; init; }

        [JsonPropertyName("useFsForceIgnore")]
        public required bool UseFsForceIgnore { get; init; }

        [JsonPropertyName("components")]
        public required IReadOnlyList<NormalizedComponent> Components { get; init; }

        [JsonPropertyName("filter")]
        public IReadOnlyList<FilterMember>? Filter { get; init; }
    }

    private sealed record FilterMember
    {
        [JsonPropertyName("type")]
        public required string Type { get; init; }

        [JsonPropertyName("fullName")]
        public required string FullName { get; init; }
    }

    private sealed record NormalizedComponent
    {
        [JsonPropertyName("typeId")]
        public required string TypeId { get; init; }

        [JsonPropertyName("typeName")]
        public required string TypeName { get; init; }

        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("fullName")]
        public required string FullName { get; init; }

        [JsonPropertyName("isAddressable")]
        public required bool IsAddressable { get; init; }

        [JsonPropertyName("xml")]
        public string? Xml { get; init; }

        [JsonPropertyName("content")]
        public string? Content { get; init; }

        [JsonPropertyName("parentFullName")]
        public string? ParentFullName { get; init; }

        [JsonPropertyName("walkContent")]
        public required IReadOnlyList<string> WalkContent { get; init; }

        [JsonPropertyName("children")]
        public required IReadOnlyList<NormalizedComponent> Children { get; init; }
    }
}
