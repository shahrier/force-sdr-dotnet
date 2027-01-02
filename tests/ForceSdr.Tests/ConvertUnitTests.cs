using System.IO.Compression;
using System.Text;
using ForceSdr.Collections;
using ForceSdr.Convert;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class ConvertUnitTests
{
    [Fact]
    public void ConvertToMdapiDirectory_EmitsDestructiveManifestsAndSkipsDeletedFiles()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-destr-{Guid.NewGuid():N}");
        try
        {
            string outDir = Path.Combine(tmp, "out");
            VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
            {
                ["/src/classes/Keep.cls"] = "public class Keep {}",
                ["/src/classes/Keep.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>",
                ["/src/classes/DeleteMe.cls"] = "public class DeleteMe {}",
                ["/src/classes/DeleteMe.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>"
            });

            var registry = new RegistryAccess();
            var resolver = new MetadataResolver(registry, tree, useFsForceIgnore: false);
            var set = new ComponentSet(registry) { SourceApiVersion = "68.0" };
            set.Add(Assert.Single(resolver.GetComponentsFromPath("/src/classes/Keep.cls")));
            set.Add(Assert.Single(resolver.GetComponentsFromPath("/src/classes/DeleteMe.cls")), DestructiveChangesType.Post);

            var converter = new MetadataConverter(registry);
            ConvertResult result = converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions
            {
                Type = ConvertOutputType.Directory,
                OutputDirectory = outDir,
                GenUniqueDir = false
            });

            Assert.True(File.Exists(Path.Combine(outDir, "package.xml")));
            Assert.True(File.Exists(Path.Combine(outDir, "destructiveChangesPost.xml")));
            Assert.True(File.Exists(Path.Combine(outDir, "classes", "Keep.cls")));
            Assert.False(File.Exists(Path.Combine(outDir, "classes", "DeleteMe.cls")));
            Assert.Contains("destructiveChangesPost.xml", result.WrittenFiles);
            Assert.Contains("DeleteMe", File.ReadAllText(Path.Combine(outDir, "destructiveChangesPost.xml")));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void StaticResource_RejectsNonArchiveDirectoryAndZipSlipEntry()
    {
        var registry = new RegistryAccess();
        var converter = new MetadataConverter(registry);

        // Directory with non-archive contentType
        VirtualTreeContainer badDirTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/staticresources/bad.resource-meta.xml"] =
                "<StaticResource xmlns=\"http://soap.sforce.com/2006/04/metadata\"><cacheControl>Public</cacheControl><contentType>image/png</contentType></StaticResource>",
            ["/src/staticresources/bad/file.png"] = "not-a-zip"
        });
        ComponentSet badDirSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = badDirTree,
            Registry = registry,
            UseFsForceIgnore = false
        });
        Assert.Throws<ConversionException>(() =>
            converter.Convert(badDirSet, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));

        // MDAPI .resource archive containing zip-slip entry
        byte[] maliciousZip;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry entry = zip.CreateEntry("../evil.txt");
                using Stream s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes("boom"));
            }

            maliciousZip = ms.ToArray();
        }

        VirtualTreeContainer slipTree = VirtualTreeContainer.FromFiles(new Dictionary<string, byte[]>
        {
            ["/md/staticresources/evil.resource"] = maliciousZip,
            ["/md/staticresources/evil.resource-meta.xml"] = Encoding.UTF8.GetBytes(
                "<StaticResource xmlns=\"http://soap.sforce.com/2006/04/metadata\"><cacheControl>Public</cacheControl><contentType>application/zip</contentType></StaticResource>")
        });
        ComponentSet slipSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/md"],
            Tree = slipTree,
            Registry = registry,
            UseFsForceIgnore = false
        });
        Assert.Throws<ConversionException>(() =>
            converter.Convert(slipSet, MetadataFormat.Source, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/abs.txt")]
    [InlineData("C:/abs.txt")]
    [InlineData("bad\0.txt")]
    public void StaticResource_RejectsAllUnsafeZipEntries(string entryPath)
    {
        byte[] badZipBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry entry = zip.CreateEntry(entryPath);
                using Stream s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes("bad"));
            }

            badZipBytes = ms.ToArray();
        }

        VirtualTreeContainer tree = VirtualTreeContainer.FromFiles(new Dictionary<string, byte[]>
        {
            ["/md/staticresources/bad.resource"] = badZipBytes,
            ["/md/staticresources/bad.resource-meta.xml"] = Encoding.UTF8.GetBytes(
                "<StaticResource xmlns=\"http://soap.sforce.com/2006/04/metadata\"><cacheControl>Public</cacheControl><contentType>application/zip</contentType></StaticResource>")
        });

        var registry = new RegistryAccess();
        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/md"],
            Tree = tree,
            Registry = registry,
            UseFsForceIgnore = false
        });

        var converter = new MetadataConverter(registry);
        Assert.Throws<ConversionException>(() =>
            converter.Convert(set, MetadataFormat.Source, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Theory]
    [InlineData("/classes/Abs.cls", typeof(ConversionException))]
    [InlineData("classes/bad\0.cls", typeof(ConversionException))]
    [InlineData("../escape.cls", typeof(InvalidOperationException))]
    [InlineData("C:/drive.cls", typeof(ConversionException))]
    public void MetadataConverter_RejectsUnsafeNormalizedOutputPaths(string badOutputPath, Type expectedException)
    {
        var registry = new RegistryAccess();
        var badType = new MetadataType
        {
            Id = "apexclass",
            Name = "ApexClass",
            DirectoryName = badOutputPath,
            Suffix = "cls"
        };
        var comp = new SourceComponent("Bad", badType, VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/Bad.cls"] = "public class Bad {}",
            ["/src/Bad.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>"
        }), ForceIgnore.Empty, xml: "/src/Bad.cls-meta.xml", content: "/src/Bad.cls");

        var set = new ComponentSet(registry);
        set.Add(comp);

        var converter = new MetadataConverter(registry);
        Assert.Throws(expectedException, () =>
            converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Theory]
    [InlineData("{invalid json")]
    [InlineData("{\"unknownProp\":true}")]
    [InlineData("{\"outputDir\":\"../outside\"}")]
    public void UiBundle_RejectsInvalidDescriptorJson(string descriptorJson)
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = descriptorJson,
            ["/src/uiBundles/demo/dist/index.html"] = "<html></html>"
        });

        var converter = new MetadataConverter();
        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        Assert.Throws<InvalidUiBundleConfigException>(() =>
            converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Fact]
    public void UiBundle_RejectsMissingOrEmptyOutputDir()
    {
        VirtualTreeContainer missingDirTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = "{\"outputDir\":\"dist\"}"
        });

        var converter = new MetadataConverter();
        ComponentSet missingSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = missingDirTree,
            UseFsForceIgnore = false
        });
        Assert.Throws<ExpectedSourceFilesException>(() =>
            converter.Convert(missingSet, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));

        VirtualTreeContainer emptyDirTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = "{\"outputDir\":\"dist\"}"
        });
        emptyDirTree.AddDirectory("/src/uiBundles/demo/dist");

        ComponentSet emptySet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = emptyDirTree,
            UseFsForceIgnore = false
        });
        Assert.Throws<ExpectedSourceFilesException>(() =>
            converter.Convert(emptySet, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Fact]
    public void MdapiZip_CanBeResolvedDirectlyByZipTreeContainer()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/classes/Sample.cls"] = "public class Sample {}",
            ["/src/classes/Sample.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>",
            ["/src/objects/Box__c/Box__c.object-meta.xml"] = "<CustomObject xmlns=\"http://soap.sforce.com/2006/04/metadata\"><label>Box</label></CustomObject>",
            ["/src/objects/Box__c/fields/Width__c.field-meta.xml"] = "<CustomField xmlns=\"http://soap.sforce.com/2006/04/metadata\"><fullName>Width__c</fullName><type>Number</type></CustomField>"
        });

        var converter = new MetadataConverter();
        ComponentSet sourceSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            UseFsForceIgnore = false
        });
        ConvertResult result = converter.Convert(sourceSet, MetadataFormat.Metadata, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.NotNull(result.ZipBuffer);
        using var ms = new MemoryStream(result.ZipBuffer, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        var zipTree = new ZipTreeContainer(archive);
        ComponentSet resolved = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["."],
            Tree = zipTree,
            UseFsForceIgnore = false
        });

        Assert.True(resolved.Has(new MetadataMember("Sample", "ApexClass")));
        Assert.True(resolved.Has(new MetadataMember("Box__c", "CustomObject")));
    }

    [Fact]
    public void Profile_RoundTripsSourceToMdapiAndPreservesPrefixedNamespaces()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/profiles/CustomOps.profile-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Profile xmlns="http://soap.sforce.com/2006/04/metadata" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                    <custom>true</custom>
                    <description xsi:nil="true"/>
                    <userLicense>Salesforce</userLicense>
                    <classAccesses>
                        <apexClass>Helper</apexClass>
                        <enabled>true</enabled>
                    </classAccesses>
                    <classAccesses>
                        <apexClass>Helper</apexClass>
                        <enabled>true</enabled>
                    </classAccesses>
                </Profile>
                """
        });

        var converter = new MetadataConverter();
        ComponentSet sourceSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        ConvertResult mdapiZip = converter.Convert(sourceSet, MetadataFormat.Metadata, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.NotNull(mdapiZip.ZipBuffer);
        using var ms = new MemoryStream(mdapiZip.ZipBuffer, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry? entry = archive.GetEntry("profiles/CustomOps.profile");
        Assert.NotNull(entry);

        string mdapiXml;
        using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
        {
            mdapiXml = reader.ReadToEnd();
        }

        Assert.Contains("xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", mdapiXml, StringComparison.Ordinal);
        Assert.Contains("xsi:nil=\"true\"", mdapiXml, StringComparison.Ordinal);
        // Single fragment preserves duplicate entries verbatim (matches upstream SDR 13.18.0).
        Assert.Equal(2, mdapiXml.Split("<classAccesses>", StringSplitOptions.None).Length - 1);

        var zipTree = new ZipTreeContainer(archive);
        ComponentSet mdapiSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["."],
            Tree = zipTree,
            UseFsForceIgnore = false
        });

        ConvertResult backToSource = converter.Convert(mdapiSet, MetadataFormat.Source, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });
        Assert.NotNull(backToSource.ZipBuffer);
        using var srcMs = new MemoryStream(backToSource.ZipBuffer, writable: false);
        using var srcArchive = new ZipArchive(srcMs, ZipArchiveMode.Read);
        ZipArchiveEntry? srcEntry = srcArchive.GetEntry("main/default/profiles/CustomOps.profile-meta.xml");
        Assert.NotNull(srcEntry);

        using var srcReader = new StreamReader(srcEntry.Open(), Encoding.UTF8);
        string srcXml = srcReader.ReadToEnd();
        Assert.Contains("xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", srcXml, StringComparison.Ordinal);
        Assert.Contains("xsi:nil=\"true\"", srcXml, StringComparison.Ordinal);
    }

    [Fact]
    public void Profile_MergesMultipleSourceFragmentsAndRejectsSingletonConflict()
    {
        VirtualTreeContainer mergeTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/pkg1/profiles/Admin.profile-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Profile xmlns="http://soap.sforce.com/2006/04/metadata">
                    <custom>true</custom>
                    <description>Shared</description>
                    <classAccesses>
                        <apexClass>Alpha</apexClass>
                        <enabled>true</enabled>
                    </classAccesses>
                </Profile>
                """,
            ["/pkg2/profiles/Admin.profile-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Profile xmlns="http://soap.sforce.com/2006/04/metadata">
                    <description>Shared</description>
                    <classAccesses>
                        <apexClass>Alpha</apexClass>
                        <enabled>true</enabled>
                    </classAccesses>
                    <classAccesses>
                        <apexClass>Beta</apexClass>
                        <enabled>true</enabled>
                    </classAccesses>
                </Profile>
                """
        });

        var converter = new MetadataConverter();
        ComponentSet mergedSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/pkg1", "/pkg2"],
            Tree = mergeTree,
            UseFsForceIgnore = false
        });

        ConvertResult mergedResult = converter.Convert(mergedSet, MetadataFormat.Metadata, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.NotNull(mergedResult.ZipBuffer);
        using var ms = new MemoryStream(mergedResult.ZipBuffer, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry? entry = archive.GetEntry("profiles/Admin.profile");
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        string xml = reader.ReadToEnd();
        Assert.Equal(2, xml.Split("<classAccesses>", StringSplitOptions.None).Length - 1);
        Assert.Contains("Alpha", xml, StringComparison.Ordinal);
        Assert.Contains("Beta", xml, StringComparison.Ordinal);
        Assert.Contains("<description>Shared</description>", xml, StringComparison.Ordinal);

        // Conflicting singleton tag (<description>) must throw ConversionException.
        VirtualTreeContainer conflictTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/pkg1/profiles/Admin.profile-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Profile xmlns="http://soap.sforce.com/2006/04/metadata">
                    <description>First</description>
                </Profile>
                """,
            ["/pkg2/profiles/Admin.profile-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Profile xmlns="http://soap.sforce.com/2006/04/metadata">
                    <description>Second</description>
                </Profile>
                """
        });

        ComponentSet conflictSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/pkg1", "/pkg2"],
            Tree = conflictTree,
            UseFsForceIgnore = false
        });

        ConversionException ex = Assert.Throws<ConversionException>(() =>
            converter.Convert(conflictSet, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
        Assert.Contains("conflicting values for singleton tag description", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"routing\":{\"spa\":true}}")]
    [InlineData("{\"routing\":{}}")]
    [InlineData("{\"routing\":{\"trailingSlash\":\"sometimes\"}}")]
    [InlineData("{\"routing\":{\"fileBasedRouting\":\"yes\"}}")]
    [InlineData("{\"routing\":{\"redirects\":[{\"route\":\"/old\",\"redirect\":\"/new\",\"statusCode\":200}]}}")]
    [InlineData("{\"routing\":{\"redirects\":[{\"route\":\"/old\",\"redirect\":\"/new\",\"statusCode\":301.5}]}}")]
    [InlineData("{\"routing\":{\"rewrites\":[{\"route\":\"/app\",\"rewrite\":\"../escape.html\"}]}}")]
    [InlineData("{\"headers\":[]}")]
    [InlineData("{\"headers\":[{\"source\":\"/*\",\"extra\":true}]}")]
    [InlineData("{\"headers\":[{\"source\":\"/*\",\"headers\":[{\"key\":\"X-Test\",\"value\":\"\"}]}]}")]
    public void UiBundle_RejectsInvalidRoutingAndHeaders(string descriptorJson)
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = descriptorJson,
            ["/src/uiBundles/demo/dist/index.html"] = "<html></html>"
        });

        var converter = new MetadataConverter();
        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        Assert.Throws<InvalidUiBundleConfigException>(() =>
            converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"unknown\":true}")]
    [InlineData("{\"mcpResources\":[]}")]
    [InlineData("{\"mcpResources\":[{\"name\":\"bad name\",\"path\":\"dist/index.html\"}]}")]
    [InlineData("{\"mcpResources\":[{\"name\":\"a\",\"path\":\"dist/index.html\"},{\"name\":\"a\",\"path\":\"dist/index.html\"}]}")]
    [InlineData("{\"mcpResources\":[{\"name\":\"home\",\"path\":\"/dist/index.html\"}]}")]
    [InlineData("{\"mcpResources\":[{\"name\":\"home\",\"path\":\"dist/app.js\"}]}")]
    [InlineData("{\"mcpResources\":[{\"name\":\"home\",\"path\":\"dist//index.html\"}]}")]
    public void UiBundle_RejectsInvalidMcpResourcesJson(string mcpJson)
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = "{\"outputDir\":\"dist\"}",
            ["/src/uiBundles/demo/mcp-resources.json"] = mcpJson,
            ["/src/uiBundles/demo/dist/index.html"] = "<html></html>",
            ["/src/uiBundles/demo/dist/app.js"] = "console.log(1);"
        });

        var converter = new MetadataConverter();
        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        Assert.Throws<InvalidUiBundleConfigException>(() =>
            converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Fact]
    public void UiBundle_RejectsMissingFallbackRewriteAndMcpTargetFiles()
    {
        var converter = new MetadataConverter();

        // Missing fallback
        VirtualTreeContainer missingFallback = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = "{\"outputDir\":\"dist\",\"routing\":{\"fallback\":\"missing.html\"}}",
            ["/src/uiBundles/demo/dist/index.html"] = "<html></html>"
        });
        Assert.Throws<ExpectedSourceFilesException>(() =>
            converter.Convert(
                ComponentSet.FromSource(new FromSourceOptions { FsPaths = ["/src"], Tree = missingFallback, UseFsForceIgnore = false }),
                MetadataFormat.Metadata,
                new ConvertOutputOptions { Type = ConvertOutputType.Zip }));

        // Missing rewrite target
        VirtualTreeContainer missingRewrite = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = "{\"outputDir\":\"dist\",\"routing\":{\"rewrites\":[{\"route\":\"/app\",\"rewrite\":\"missing.html\"}]}}",
            ["/src/uiBundles/demo/dist/index.html"] = "<html></html>"
        });
        Assert.Throws<ExpectedSourceFilesException>(() =>
            converter.Convert(
                ComponentSet.FromSource(new FromSourceOptions { FsPaths = ["/src"], Tree = missingRewrite, UseFsForceIgnore = false }),
                MetadataFormat.Metadata,
                new ConvertOutputOptions { Type = ConvertOutputType.Zip }));

        // Missing MCP resource file
        VirtualTreeContainer missingMcp = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] = "{\"outputDir\":\"dist\"}",
            ["/src/uiBundles/demo/mcp-resources.json"] = "{\"mcpResources\":[{\"name\":\"home\",\"path\":\"dist/missing.html\"}]}",
            ["/src/uiBundles/demo/dist/index.html"] = "<html></html>"
        });
        Assert.Throws<ExpectedSourceFilesException>(() =>
            converter.Convert(
                ComponentSet.FromSource(new FromSourceOptions { FsPaths = ["/src"], Tree = missingMcp, UseFsForceIgnore = false }),
                MetadataFormat.Metadata,
                new ConvertOutputOptions { Type = ConvertOutputType.Zip }));
    }

    [Fact]
    public void UiBundle_AcceptsValidRoutingHeadersAndMcpResources()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/uiBundles/demo/demo.uibundle-meta.xml"] =
                "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>Demo</masterLabel></UIBundle>",
            ["/src/uiBundles/demo/ui-bundle.json"] =
                """
                {
                  "outputDir": "dist",
                  "routing": {
                    "trailingSlash": "never",
                    "fileBasedRouting": false,
                    "fallback": "/index.html",
                    "rewrites": [{ "route": "/app/*", "rewrite": "index.html" }],
                    "redirects": [{ "route": "/old", "redirect": "/new", "statusCode": 308 }]
                  },
                  "headers": [
                    { "source": "/assets/*", "headers": [{ "key": "Cache-Control", "value": "public, max-age=3600" }] }
                  ]
                }
                """,
            ["/src/uiBundles/demo/mcp-resources.json"] =
                """
                {
                  "mcpResources": [{ "name": "order-summary.v1", "path": "./dist/index.html" }]
                }
                """,
            ["/src/uiBundles/demo/dist/index.html"] = "<html><body>ok</body></html>"
        });

        var converter = new MetadataConverter();
        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        ConvertResult result = converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.NotNull(result.ZipBuffer);
        Assert.Contains("uiBundles/demo/ui-bundle.json", result.WrittenFiles);
        Assert.Contains("uiBundles/demo/mcp-resources.json", result.WrittenFiles);
    }

    [Fact]
    public void MergeConvert_UpdatesApexLwcStaticResourceAndDecomposedObjectInPlaceWithoutClobberingParent()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-merge-core-{Guid.NewGuid():N}");
        try
        {
            string localPkg = Path.Combine(tmp, "pkg-custom");
            string defaultDir = Path.Combine(tmp, "force-app");
            Directory.CreateDirectory(defaultDir);

            // Local files in a non-default package directory
            string clsPath = Path.Combine(localPkg, "classes", "Sample.cls");
            Directory.CreateDirectory(Path.GetDirectoryName(clsPath)!);
            File.WriteAllText(clsPath, "public class Sample { /* v1 */ }");
            File.WriteAllText(Path.Combine(localPkg, "classes", "Sample.cls-meta.xml"),
                "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>");

            string lwcJs = Path.Combine(localPkg, "lwc", "card", "card.js");
            Directory.CreateDirectory(Path.GetDirectoryName(lwcJs)!);
            File.WriteAllText(lwcJs, "// v1");
            File.WriteAllText(Path.Combine(localPkg, "lwc", "card", "card.js-meta.xml"),
                "<LightningComponentBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion></LightningComponentBundle>");

            string srPng = Path.Combine(localPkg, "staticresources", "logo.png");
            Directory.CreateDirectory(Path.GetDirectoryName(srPng)!);
            File.WriteAllBytes(srPng, [0x01, 0x02]);
            File.WriteAllText(Path.Combine(localPkg, "staticresources", "logo.resource-meta.xml"),
                "<StaticResource xmlns=\"http://soap.sforce.com/2006/04/metadata\"><cacheControl>Public</cacheControl><contentType>image/png</contentType></StaticResource>");

            string objXml = Path.Combine(localPkg, "objects", "Box__c", "Box__c.object-meta.xml");
            string fieldXml = Path.Combine(localPkg, "objects", "Box__c", "fields", "Width__c.field-meta.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(fieldXml)!);
            File.WriteAllText(objXml, "<CustomObject xmlns=\"http://soap.sforce.com/2006/04/metadata\"><label>Box</label><pluralLabel>Boxes</pluralLabel></CustomObject>");
            File.WriteAllText(fieldXml, "<CustomField xmlns=\"http://soap.sforce.com/2006/04/metadata\"><fullName>Width__c</fullName><label>Old Width</label><type>Number</type></CustomField>");

            var registry = new RegistryAccess();
            ComponentSet localSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = [localPkg],
                Registry = registry,
                UseFsForceIgnore = false
            });

            // Incoming MDAPI virtual tree (Box__c contains ONLY field, no object-level tags)
            VirtualTreeContainer mdapiTree = VirtualTreeContainer.FromFiles(new Dictionary<string, byte[]>
            {
                ["/md/classes/Sample.cls"] = Encoding.UTF8.GetBytes("public class Sample { /* v2 */ }"),
                ["/md/classes/Sample.cls-meta.xml"] = Encoding.UTF8.GetBytes("<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>"),
                ["/md/lwc/card/card.js"] = Encoding.UTF8.GetBytes("// v2"),
                ["/md/lwc/card/card.js-meta.xml"] = Encoding.UTF8.GetBytes("<LightningComponentBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion></LightningComponentBundle>"),
                ["/md/staticresources/logo.resource"] = [0x0A, 0x0B, 0x0C],
                ["/md/staticresources/logo.resource-meta.xml"] = Encoding.UTF8.GetBytes("<StaticResource xmlns=\"http://soap.sforce.com/2006/04/metadata\"><cacheControl>Public</cacheControl><contentType>image/png</contentType></StaticResource>"),
                ["/md/objects/Box__c.object"] = Encoding.UTF8.GetBytes(
                    "<CustomObject xmlns=\"http://soap.sforce.com/2006/04/metadata\"><fields><fullName>Width__c</fullName><label>New Width</label><type>Number</type></fields></CustomObject>")
            });

            ComponentSet incomingSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = ["/md"],
                Tree = mdapiTree,
                Registry = registry,
                UseFsForceIgnore = false
            });

            var converter = new MetadataConverter(registry);
            converter.Convert(incomingSet, MetadataFormat.Source, new ConvertOutputOptions
            {
                Type = ConvertOutputType.Merge,
                DefaultDirectory = defaultDir,
                MergeWith = localSet
            });

            Assert.Contains("v2", File.ReadAllText(clsPath), StringComparison.Ordinal);
            Assert.Contains("v2", File.ReadAllText(lwcJs), StringComparison.Ordinal);
            Assert.Equal([0x0A, 0x0B, 0x0C], File.ReadAllBytes(srPng));
            Assert.Contains("New Width", File.ReadAllText(fieldXml), StringComparison.Ordinal);
            // Local parent CustomObject meta file must NOT be clobbered by empty incoming parent!
            Assert.Contains("<pluralLabel>Boxes</pluralLabel>", File.ReadAllText(objXml), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void MergeConvert_CustomLabelsPreservesUntouchedLabelsAndRoutesAcrossSplitPackages()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-merge-labels-{Guid.NewGuid():N}");
        try
        {
            string pkgA = Path.Combine(tmp, "pkg-a", "labels");
            string defaultDir = Path.Combine(tmp, "force-app");
            Directory.CreateDirectory(pkgA);
            Directory.CreateDirectory(defaultDir);

            string labelsA = Path.Combine(pkgA, "CustomLabels.labels-meta.xml");
            File.WriteAllText(labelsA,
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <CustomLabels xmlns="http://soap.sforce.com/2006/04/metadata">
                    <labels><fullName>Keep_Me</fullName><value>Untouched</value></labels>
                    <labels><fullName>Update_Me</fullName><value>Old</value></labels>
                </CustomLabels>
                """);

            var registry = new RegistryAccess();
            ComponentSet localSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = [Path.Combine(tmp, "pkg-a")],
                Registry = registry,
                UseFsForceIgnore = false
            });

            VirtualTreeContainer mdapiTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
            {
                ["/md/labels/CustomLabels.labels"] =
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <CustomLabels xmlns="http://soap.sforce.com/2006/04/metadata">
                        <labels><fullName>Update_Me</fullName><value>New</value></labels>
                        <labels><fullName>Brand_New</fullName><value>Added</value></labels>
                    </CustomLabels>
                    """
            });
            ComponentSet incomingSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = ["/md"],
                Tree = mdapiTree,
                Registry = registry,
                UseFsForceIgnore = false
            });

            var converter = new MetadataConverter(registry);
            converter.Convert(incomingSet, MetadataFormat.Source, new ConvertOutputOptions
            {
                Type = ConvertOutputType.Merge,
                DefaultDirectory = defaultDir,
                MergeWith = localSet
            });

            string updatedPkgA = File.ReadAllText(labelsA);
            Assert.Contains("<value>Untouched</value>", updatedPkgA, StringComparison.Ordinal);
            Assert.Contains("<value>New</value>", updatedPkgA, StringComparison.Ordinal);
            Assert.DoesNotContain("Brand_New", updatedPkgA, StringComparison.Ordinal);

            string defaultLabels = Path.Combine(defaultDir, "main", "default", "labels", "CustomLabels.labels-meta.xml");
            Assert.True(File.Exists(defaultLabels));
            Assert.Contains("Brand_New", File.ReadAllText(defaultLabels), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void MergeConvert_MultiFragmentProfilesUpdatesOwningFragmentAndRoutesNewEntriesToDefault()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-merge-prof-{Guid.NewGuid():N}");
        try
        {
            string pkgA = Path.Combine(tmp, "pkg-a", "profiles");
            string defaultDir = Path.Combine(tmp, "force-app");
            Directory.CreateDirectory(pkgA);
            Directory.CreateDirectory(defaultDir);

            string profA = Path.Combine(pkgA, "Ops.profile-meta.xml");
            File.WriteAllText(profA,
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Profile xmlns="http://soap.sforce.com/2006/04/metadata">
                    <classAccesses>
                        <apexClass>Alpha</apexClass>
                        <enabled>false</enabled>
                    </classAccesses>
                    <layoutAssignments>
                        <layout>Account-Old Layout</layout>
                    </layoutAssignments>
                </Profile>
                """);

            var registry = new RegistryAccess();
            ComponentSet localSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = [Path.Combine(tmp, "pkg-a")],
                Registry = registry,
                UseFsForceIgnore = false
            });

            VirtualTreeContainer mdapiTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
            {
                ["/md/profiles/Ops.profile"] =
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <Profile xmlns="http://soap.sforce.com/2006/04/metadata" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                        <classAccesses>
                            <apexClass>Alpha</apexClass>
                            <enabled>true</enabled>
                        </classAccesses>
                        <classAccesses>
                            <apexClass>Gamma</apexClass>
                            <enabled>true</enabled>
                        </classAccesses>
                        <layoutAssignments>
                            <layout>Account-New Layout</layout>
                        </layoutAssignments>
                    </Profile>
                    """
            });
            ComponentSet incomingSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = ["/md"],
                Tree = mdapiTree,
                Registry = registry,
                UseFsForceIgnore = false
            });

            var converter = new MetadataConverter(registry);
            converter.Convert(incomingSet, MetadataFormat.Source, new ConvertOutputOptions
            {
                Type = ConvertOutputType.Merge,
                DefaultDirectory = defaultDir,
                MergeWith = localSet
            });

            string updatedA = File.ReadAllText(profA);
            Assert.Contains("<enabled>true</enabled>", updatedA, StringComparison.Ordinal);
            Assert.Contains("Account-New Layout", updatedA, StringComparison.Ordinal);
            Assert.Contains("xmlns:xsi", updatedA, StringComparison.Ordinal);
            Assert.DoesNotContain("Gamma", updatedA, StringComparison.Ordinal);

            string defaultProf = Path.Combine(defaultDir, "main", "default", "profiles", "Ops.profile-meta.xml");
            Assert.True(File.Exists(defaultProf));
            Assert.Contains("Gamma", File.ReadAllText(defaultProf), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public void MergeConvert_ThrowsWhenTargetFormatIsMetadata()
    {
        var converter = new MetadataConverter();
        Assert.Throws<ConversionException>(() =>
            converter.Convert(
                new ComponentSet(),
                MetadataFormat.Metadata,
                new ConvertOutputOptions { Type = ConvertOutputType.Merge, DefaultDirectory = Path.GetTempPath() }));
    }

    [Fact]
    public void MetadataXmlSerializer_MatchesFastXmlBuilderFormattingForEmptyElementsEntitiesAndCData()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/objects/Widget__c/Widget__c.object-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <CustomObject xmlns="http://soap.sforce.com/2006/04/metadata">
                    <label>Widget</label>
                    <searchLayouts/>
                </CustomObject>
                """,
            ["/src/objects/Widget__c/validationRules/Quote_Rule.validationRule-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <ValidationRule xmlns="http://soap.sforce.com/2006/04/metadata">
                    <fullName>Quote_Rule</fullName>
                    <active>true</active>
                    <errorConditionFormula>Name = "Test" &amp;&amp; Description__c != 'N/A'</errorConditionFormula>
                    <errorMessage>Invalid &lt;value&gt;</errorMessage>
                </ValidationRule>
                """,
            ["/src/labels/CustomLabels.labels-meta.xml"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<CustomLabels xmlns=\"http://soap.sforce.com/2006/04/metadata\">\n" +
                "    <labels>\n" +
                "        <fullName>Special_Label</fullName>\n" +
                "        <language>en_US</language>\n" +
                "        <protected>false</protected>\n" +
                "        <shortDescription>Special</shortDescription>\n" +
                "        <value>Line1 &amp; &lt;tag&gt; 'single' \"double\"\r\nLine2</value>\n" +
                "        <!-- Keep comment -->\n" +
                "    </labels>\n" +
                "    <labels>\n" +
                "        <fullName>CData_Label</fullName>\n" +
                "        <language>en_US</language>\n" +
                "        <protected>false</protected>\n" +
                "        <shortDescription>CData</shortDescription>\n" +
                "        <value><![CDATA[a < b & 'c' \"d\"]]></value>\n" +
                "    </labels>\n" +
                "</CustomLabels>\n"
        });

        var converter = new MetadataConverter();
        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        ConvertResult zip = converter.Convert(set, MetadataFormat.Metadata, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.NotNull(zip.ZipBuffer);
        using var ms = new MemoryStream(zip.ZipBuffer, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        string ReadEntry(string entryPath)
        {
            ZipArchiveEntry? entry = archive.GetEntry(entryPath);
            Assert.NotNull(entry);
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }

        string objectXml = ReadEntry("objects/Widget__c.object");
        Assert.Contains("    <searchLayouts></searchLayouts>\n", objectXml, StringComparison.Ordinal);
        Assert.DoesNotContain("<searchLayouts />", objectXml, StringComparison.Ordinal);
        Assert.Contains(
            "        <errorConditionFormula>Name = &quot;Test&quot; &amp;&amp; Description__c != &apos;N/A&apos;</errorConditionFormula>\n",
            objectXml,
            StringComparison.Ordinal);
        Assert.Contains(
            "        <errorMessage>Invalid &lt;value&gt;</errorMessage>\n",
            objectXml,
            StringComparison.Ordinal);
        int xmlnsCount = objectXml.Split("xmlns=\"http://soap.sforce.com/2006/04/metadata\"").Length - 1;
        Assert.Equal(1, xmlnsCount);

        string labelsXml = ReadEntry("labels/CustomLabels.labels");
        Assert.Contains(
            "        <value>Line1 &amp; &lt;tag&gt; &apos;single&apos; &quot;double&quot;\nLine2</value>\n",
            labelsXml,
            StringComparison.Ordinal);
        Assert.Contains(
            "        <value><![CDATA[a < b & 'c' \"d\"]]></value>\n",
            labelsXml,
            StringComparison.Ordinal);
        Assert.Contains("        <!-- Keep comment -->\n", labelsXml, StringComparison.Ordinal);
    }
}
