using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Convert;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class ConvertParityTests
{
    private static readonly Lazy<ConvertSnapshot> Snapshot = new(LoadSnapshot);
    private static readonly Lazy<string> RepoRoot = new(FindRepoRoot);

    [Fact]
    public void UpstreamVersion_MatchesEmbeddedRegistryData()
    {
        Assert.Equal(EmbeddedRegistryData.UpstreamSdrVersion, Snapshot.Value.UpstreamVersion);
    }

    [Fact]
    public void AllConvertCases_MatchParitySnapshot()
    {
        string basicDir = Path.Combine(RepoRoot.Value, "parity", "fixtures", "resolve-basic");
        var converter = new MetadataConverter();

        foreach (ConvertCase expectedCase in Snapshot.Value.Cases)
        {
            List<ConvertEntry> actualEntries = RunCase(expectedCase.Name, basicDir, converter);

            Assert.Equal(
                expectedCase.Entries.Select(e => e.Path),
                actualEntries.Select(e => e.Path));

            for (int i = 0; i < expectedCase.Entries.Count; i++)
            {
                ConvertEntry exp = expectedCase.Entries[i];
                ConvertEntry act = actualEntries[i];
                string ctx = $"{expectedCase.Name}:{exp.Path}";

                Assert.True(exp.Kind == act.Kind, $"{ctx}: kind expected '{exp.Kind}', got '{act.Kind}'");
                if (exp.Kind == "xml")
                {
                    if (exp.Path == "package.xml")
                    {
                        Assert.Equal(exp.Content, act.Content);
                    }
                    else
                    {
                        AssertXmlEquivalent(exp.Content!, act.Content!, ctx);
                    }
                }
                else if (exp.Kind == "zip")
                {
                    Assert.Equal(exp.InnerZipEntries.Count, act.InnerZipEntries.Count);
                    for (int j = 0; j < exp.InnerZipEntries.Count; j++)
                    {
                        Assert.Equal(exp.InnerZipEntries[j].Path, act.InnerZipEntries[j].Path);
                        Assert.Equal(exp.InnerZipEntries[j].Sha256, act.InnerZipEntries[j].Sha256);
                    }
                }
                else
                {
                    Assert.True(exp.Sha256 == act.Sha256, $"{ctx}: sha256 mismatch");
                }
            }
        }
    }

    private static List<ConvertEntry> RunCase(string name, string basicDir, MetadataConverter converter)
    {
        switch (name)
        {
            case "source-to-mdapi-zip-basic":
            {
                ComponentSet set = ComponentSet.FromSource(basicDir);
                set.SourceApiVersion = "68.0";
                ConvertResult res = converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions
                {
                    Type = ConvertOutputType.Zip
                });
                return DescribeZip(res.ZipBuffer!);
            }

            case "source-to-mdapi-custom-label-slice":
            {
                ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
                {
                    FsPaths = [basicDir],
                    Include = new ComponentSet([new MetadataMember("Alpha_Banner", "CustomLabel")])
                });
                set.SourceApiVersion = "68.0";
                ConvertResult res = converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions
                {
                    Type = ConvertOutputType.Zip
                });
                return DescribeZip(res.ZipBuffer!);
            }

            case "source-to-mdapi-field-slice":
            {
                ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
                {
                    FsPaths = [basicDir],
                    Include = new ComponentSet(
                    [
                        new MetadataMember("Invoice__c.Amount__c", "CustomField"),
                        new MetadataMember("Account.External_Ref__c", "CustomField")
                    ])
                });
                set.SourceApiVersion = "68.0";
                ConvertResult res = converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions
                {
                    Type = ConvertOutputType.Zip
                });
                return DescribeZip(res.ZipBuffer!);
            }

            case "mdapi-to-source-roundtrip":
            {
                string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-rt-{Guid.NewGuid():N}");
                try
                {
                    string mdapiOut = Path.Combine(tmp, "mdapi");
                    string srcOut = Path.Combine(tmp, "source");

                    ComponentSet basicSet = ComponentSet.FromSource(basicDir);
                    basicSet.SourceApiVersion = "68.0";
                    converter.Convert(basicSet, MetadataFormat.Metadata, new ConvertOutputOptions
                    {
                        Type = ConvertOutputType.Directory,
                        OutputDirectory = mdapiOut,
                        GenUniqueDir = false
                    });

                    ComponentSet mdapiSet = ComponentSet.FromSource(mdapiOut);
                    converter.Convert(mdapiSet, MetadataFormat.Source, new ConvertOutputOptions
                    {
                        Type = ConvertOutputType.Directory,
                        OutputDirectory = srcOut,
                        GenUniqueDir = false
                    });

                    return DescribeDirectory(srcOut);
                }
                finally
                {
                    if (Directory.Exists(tmp))
                    {
                        Directory.Delete(tmp, recursive: true);
                    }
                }
            }

            default:
                throw new InvalidOperationException($"Unhandled convert parity case '{name}'.");
        }
    }

    private static List<ConvertEntry> DescribeZip(byte[] zipBytes)
    {
        var entries = new List<ConvertEntry>();
        using var ms = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        foreach (ZipArchiveEntry entry in archive.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }

            byte[] buf = ReadAllBytes(entry);
            if (entry.FullName.EndsWith(".resource", StringComparison.Ordinal)
                && buf.Length >= 2 && buf[0] == 0x50 && buf[1] == 0x4B)
            {
                using var innerMs = new MemoryStream(buf, writable: false);
                using var innerArchive = new ZipArchive(innerMs, ZipArchiveMode.Read);
                var innerEntries = innerArchive.Entries
                    .Where(e => !e.FullName.EndsWith('/'))
                    .OrderBy(e => e.FullName, StringComparer.Ordinal)
                    .Select(e => new InnerZipEntry
                    {
                        Path = e.FullName,
                        Sha256 = Sha256Hex(ReadAllBytes(e))
                    })
                    .ToList();

                entries.Add(new ConvertEntry
                {
                    Path = entry.FullName,
                    Kind = "zip",
                    InnerZipEntries = innerEntries
                });
            }
            else if (IsXmlPath(entry.FullName))
            {
                entries.Add(new ConvertEntry
                {
                    Path = entry.FullName,
                    Kind = "xml",
                    Content = Encoding.UTF8.GetString(buf),
                    InnerZipEntries = []
                });
            }
            else if (IsTextPath(entry.FullName))
            {
                entries.Add(new ConvertEntry
                {
                    Path = entry.FullName,
                    Kind = "text",
                    Sha256 = Sha256Hex(buf),
                    InnerZipEntries = []
                });
            }
            else
            {
                entries.Add(new ConvertEntry
                {
                    Path = entry.FullName,
                    Kind = "binary",
                    Sha256 = Sha256Hex(buf),
                    InnerZipEntries = []
                });
            }
        }

        return entries;
    }

    private static List<ConvertEntry> DescribeDirectory(string rootDir)
    {
        var entries = new List<ConvertEntry>();
        foreach (string fullPath in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/');
            byte[] buf = File.ReadAllBytes(fullPath);

            if (IsXmlPath(rel))
            {
                entries.Add(new ConvertEntry
                {
                    Path = rel,
                    Kind = "xml",
                    Content = Encoding.UTF8.GetString(buf),
                    InnerZipEntries = []
                });
            }
            else
            {
                entries.Add(new ConvertEntry
                {
                    Path = rel,
                    Kind = "binary",
                    Sha256 = Sha256Hex(buf),
                    InnerZipEntries = []
                });
            }
        }

        entries.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return entries;
    }

    private static void AssertXmlEquivalent(string expectedXml, string actualXml, string context)
    {
        XDocument expected = XDocument.Parse(expectedXml, LoadOptions.None);
        XDocument actual = XDocument.Parse(actualXml, LoadOptions.None);

        XElement? normExpected = Canonicalize(expected.Root);
        XElement? normActual = Canonicalize(actual.Root);

        Assert.True(
            XNode.DeepEquals(normExpected, normActual),
            $"{context}: XML mismatch.\nExpected:\n{normExpected}\nActual:\n{normActual}");
    }

    private static XElement? Canonicalize(XElement? element)
    {
        if (element is null)
        {
            return null;
        }

        var canonical = new XElement(element.Name.LocalName);
        foreach (XAttribute attr in element.Attributes()
            .Where(a => !a.IsNamespaceDeclaration)
            .OrderBy(a => a.Name.ToString(), StringComparer.Ordinal))
        {
            canonical.SetAttributeValue(attr.Name, attr.Value);
        }

        if (element.HasElements)
        {
            foreach (XElement child in element.Elements())
            {
                canonical.Add(Canonicalize(child));
            }
        }
        else
        {
            canonical.Value = element.Value;
        }

        return canonical;
    }

    private static byte[] ReadAllBytes(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static string Sha256Hex(byte[] bytes) =>
        System.Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static bool IsXmlPath(string path) =>
        path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".object", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".labels", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".flow", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".permissionset", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".queue", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".approvalProcess", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".layout", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".messageChannel", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".workflow", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".sharingRules", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".assignmentRules", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".matchingRule", StringComparison.OrdinalIgnoreCase);

    private static bool IsTextPath(string path) =>
        path.EndsWith(".cls", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".trigger", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".cmp", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".email", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    private static ConvertSnapshot LoadSnapshot()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Snapshots", "convert.json");
        using FileStream stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<ConvertSnapshot>(stream)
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

    private sealed record ConvertSnapshot
    {
        [JsonPropertyName("upstreamVersion")]
        public required string UpstreamVersion { get; init; }

        [JsonPropertyName("cases")]
        public required IReadOnlyList<ConvertCase> Cases { get; init; }
    }

    private sealed record ConvertCase
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("format")]
        public required string Format { get; init; }

        [JsonPropertyName("entries")]
        public required IReadOnlyList<ConvertEntry> Entries { get; init; }
    }

    private sealed record ConvertEntry
    {
        [JsonPropertyName("path")]
        public required string Path { get; init; }

        [JsonPropertyName("kind")]
        public required string Kind { get; init; }

        [JsonPropertyName("sha256")]
        public string? Sha256 { get; init; }

        [JsonPropertyName("content")]
        public string? Content { get; init; }

        [JsonPropertyName("innerZipEntries")]
        public required IReadOnlyList<InnerZipEntry> InnerZipEntries { get; init; }
    }

    private sealed record InnerZipEntry
    {
        [JsonPropertyName("path")]
        public required string Path { get; init; }

        [JsonPropertyName("sha256")]
        public required string Sha256 { get; init; }
    }
}
