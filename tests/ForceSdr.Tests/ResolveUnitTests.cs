using System.IO.Compression;
using System.Text;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class ResolveUnitTests
{
    [Fact]
    public void VirtualTreeContainer_ResolvesApexCustomObjectAndCustomLabelsInMemory()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/proj/main/default/classes/Greeter.cls"] = "public class Greeter {}",
            ["/proj/main/default/classes/Greeter.cls-meta.xml"] =
                "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>",
            ["/proj/main/default/objects/Widget__c/Widget__c.object-meta.xml"] =
                "<CustomObject xmlns=\"http://soap.sforce.com/2006/04/metadata\"><label>Widget</label><pluralLabel>Widgets</pluralLabel><deploymentStatus>Deployed</deploymentStatus><sharingModel>ReadWrite</sharingModel></CustomObject>",
            ["/proj/main/default/objects/Widget__c/fields/Code__c.field-meta.xml"] =
                "<CustomField xmlns=\"http://soap.sforce.com/2006/04/metadata\"><fullName>Code__c</fullName><label>Code</label><type>Text</type><length>20</length></CustomField>",
            ["/proj/main/default/labels/CustomLabels.labels-meta.xml"] =
                "<CustomLabels xmlns=\"http://soap.sforce.com/2006/04/metadata\"><labels><fullName>One</fullName><value>1</value></labels><labels><fullName>Two</fullName><value>2</value></labels></CustomLabels>"
        });

        var resolver = new MetadataResolver(tree: tree, useFsForceIgnore: false);
        IReadOnlyList<SourceComponent> components = resolver.GetComponentsFromPath("/proj");

        Assert.Equal(3, components.Count);

        SourceComponent apex = Assert.Single(components, c => c.Type.Id == "apexclass");
        Assert.Equal("Greeter", apex.FullName);

        SourceComponent widget = Assert.Single(components, c => c.Type.Id == "customobject");
        Assert.Equal("Widget__c.Code__c", Assert.Single(widget.GetChildren()).FullName);

        SourceComponent labels = Assert.Single(components, c => c.Type.Id == "customlabels");
        Assert.Equal(["One", "Two"], labels.GetChildren().Select(c => c.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ZipTreeContainer_ResolvesComponentsWithoutExtractingToDisk()
    {
        using var ms = new MemoryStream();
        using (var writer = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(writer, "force-app/main/default/classes/ZipSvc.cls", "public class ZipSvc {}");
            WriteZipEntry(writer, "force-app/main/default/classes/ZipSvc.cls-meta.xml",
                "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>");
            WriteZipEntry(writer, "force-app/main/default/lwc/zipCard/zipCard.js", "export default class {}");
            WriteZipEntry(writer, "force-app/main/default/lwc/zipCard/zipCard.js-meta.xml",
                "<LightningComponentBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion></LightningComponentBundle>");
        }

        ms.Position = 0;
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        var zipTree = new ZipTreeContainer(archive);
        var resolver = new MetadataResolver(tree: zipTree, useFsForceIgnore: false);

        IReadOnlyList<SourceComponent> components = resolver.GetComponentsFromPath(".");
        Assert.Equal(2, components.Count);
        Assert.Contains(components, c => c.Type.Id == "apexclass" && c.FullName == "ZipSvc");
        Assert.Contains(components, c => c.Type.Id == "lightningcomponentbundle" && c.FullName == "zipCard");
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData(@"..\outside.txt")]
    [InlineData("nested/../../outside.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/absolute.txt")]
    [InlineData("bad\0name.txt")]
    public void ZipTreeContainer_RejectsUnsafeArchivePaths(string entryPath)
    {
        using var ms = new MemoryStream();
        using (var writer = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(writer, entryPath, "unsafe");
        }

        ms.Position = 0;
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        TypeInferenceException ex = Assert.Throws<TypeInferenceException>(() => new ZipTreeContainer(archive));
        Assert.Equal(entryPath, ex.Path);
    }

    [Fact]
    public void ForceIgnore_EvaluatesCommentsNegationDirectoryRulesAndDefaults()
    {
        string root = Path.Combine(Path.GetTempPath(), "force-sdr-ignore-unit");
        ForceIgnore ignore = ForceIgnore.FromContent(root, """
            # ignore build output and specific class
            dist/
            /force-app/main/default/flows/Skip.flow-meta.xml
            !force-app/main/default/flows/Keep.flow-meta.xml
            **/temp_*.cls
            """);

        Assert.True(ignore.Denies(Path.Combine(root, "dist", "app.js"), isDirectory: false));
        Assert.False(ignore.Denies(Path.Combine(root, "dist"), isDirectory: false));
        Assert.True(ignore.Denies(Path.Combine(root, "dist"), isDirectory: true));
        Assert.True(ignore.Denies(Path.Combine(root, "force-app/main/default/flows/Skip.flow-meta.xml"), isDirectory: false));
        Assert.False(ignore.Denies(Path.Combine(root, "force-app/main/default/flows/Keep.flow-meta.xml"), isDirectory: false));
        Assert.True(ignore.Denies(Path.Combine(root, "force-app/main/default/classes/temp_Foo.cls"), isDirectory: false));

        // Default rules
        Assert.True(ignore.Denies(Path.Combine(root, "force-app/main/default/classes/Foo.cls.dup"), isDirectory: false));
        Assert.True(ignore.Denies(Path.Combine(root, "force-app/main/default/.DS_Store"), isDirectory: false));
        Assert.False(ignore.Denies(Path.Combine(root, ".sf/orgs/00D000000000001/remoteMetadata/classes/Foo.cls"), isDirectory: false));
        Assert.True(ignore.Denies(Path.Combine(root, ".sf/orgs/00D000000000001/local/cache.json"), isDirectory: false));
    }

    [Fact]
    public void ForceIgnore_MatchesNodeIgnoreForTrailingSpacesAfterSlash()
    {
        string root = Path.Combine(Path.GetTempPath(), "force-sdr-ignore-trailing");

        ForceIgnore trimmedDir = ForceIgnore.FromContent(root, "temp/\n");
        Assert.True(trimmedDir.Denies(Path.Combine(root, "temp", "File.cls"), isDirectory: false));
        Assert.True(trimmedDir.Denies(Path.Combine(root, "main", "default", "classes", "temp", "File.cls"), isDirectory: false));

        ForceIgnore trailingSpaces = ForceIgnore.FromContent(root, "temp/   \n");
        Assert.True(trailingSpaces.Denies(Path.Combine(root, "temp", "File.cls"), isDirectory: false));
        Assert.False(trailingSpaces.Denies(Path.Combine(root, "main", "default", "classes", "temp", "File.cls"), isDirectory: false));
    }

    [Fact]
    public void Resolver_ThrowsExpectedExceptionsForInvalidLayouts()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-err-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tmp);

            // Missing path
            var resolver = new MetadataResolver(useFsForceIgnore: false);
            Assert.Throws<TypeInferenceException>(() => resolver.GetComponentsFromPath(Path.Combine(tmp, "missing")));

            // Unknown file
            string unknown = Path.Combine(tmp, "notes.txt");
            File.WriteAllText(unknown, "hello");
            Assert.Throws<TypeInferenceException>(() => resolver.GetComponentsFromPath(unknown));

            // .cls-meta.xml without .cls
            string classesDir = Path.Combine(tmp, "classes");
            Directory.CreateDirectory(classesDir);
            string orphanMeta = Path.Combine(classesDir, "Orphan.cls-meta.xml");
            File.WriteAllText(orphanMeta, "<ApexClass/>");
            Assert.Throws<ExpectedSourceFilesException>(() => resolver.GetComponentsFromPath(orphanMeta));

            // Broken UIBundle without <appName>.uibundle-meta.xml
            string brokenUi = Path.Combine(tmp, "uiBundles", "brokenApp");
            Directory.CreateDirectory(brokenUi);
            File.WriteAllText(Path.Combine(brokenUi, "ui-bundle.json"), "{\"outputDir\":\"dist\"}");
            Assert.Throws<ExpectedSourceFilesException>(() => resolver.GetComponentsFromPath(brokenUi));

            // Empty LWC directory is skipped
            string emptyLwc = Path.Combine(tmp, "lwc", "emptyWidget");
            Directory.CreateDirectory(emptyLwc);
            Assert.Empty(resolver.GetComponentsFromPath(Path.Combine(tmp, "lwc")));

            // Unexpected child inside objects/Account matches upstream SDR:
            // resolving the file standalone returns Layout, while GetChildren() on the parent CustomObject throws.
            string badChild = Path.Combine(tmp, "objects", "Account", "Bad.layout-meta.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(badChild)!);
            File.WriteAllText(badChild, "<Layout/>");
            Assert.Equal("Layout", Assert.Single(resolver.GetComponentsFromPath(badChild)).Type.Name);
            string accountXml = Path.Combine(tmp, "objects", "Account", "Account.object-meta.xml");
            File.WriteAllText(accountXml, "<CustomObject/>");
            SourceComponent account = Assert.Single(resolver.GetComponentsFromPath(accountXml));
            Assert.Throws<TypeInferenceException>(() => account.GetChildren());

            // Ignored required -meta.xml when resolving content file
            string ignoredProj = Path.Combine(tmp, "ignoredProj");
            string ignoredClasses = Path.Combine(ignoredProj, "classes");
            Directory.CreateDirectory(ignoredClasses);
            File.WriteAllText(Path.Combine(ignoredProj, ".forceignore"), "classes/Half.cls-meta.xml\n");
            string halfCls = Path.Combine(ignoredClasses, "Half.cls");
            File.WriteAllText(halfCls, "public class Half {}");
            File.WriteAllText(Path.Combine(ignoredClasses, "Half.cls-meta.xml"), "<ApexClass/>");
            var ignoreResolver = new MetadataResolver(useFsForceIgnore: true);
            Assert.Throws<UnexpectedForceIgnoreException>(() => ignoreResolver.GetComponentsFromPath(halfCls));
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
    public void GetPackageRelativePath_FormatsSourceAndMetadataLayouts()
    {
        var registry = new RegistryAccess();
        MetadataType apex = registry.GetTypeByName("ApexClass");
        var component = new SourceComponent(
            name: "Demo",
            type: apex,
            xml: "/repo/force-app/main/default/classes/Demo.cls-meta.xml",
            content: "/repo/force-app/main/default/classes/Demo.cls");

        Assert.Equal(
            Path.Combine("main", "default", "classes", "Demo.cls"),
            component.GetPackageRelativePath(component.Content!, MetadataFormat.Source));
        Assert.Equal(
            Path.Combine("classes", "Demo.cls"),
            component.GetPackageRelativePath(component.Content!, MetadataFormat.Metadata));
    }

    [Fact]
    public void FileSystemTreeCache_MatchesUncachedExistsAndFind_AndPrunesIgnoredDirsWhileKeepingRemoteMetadata()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-fscache-{Guid.NewGuid():N}");
        try
        {
            string classesDir = Path.Combine(tmp, "force-app", "main", "default", "classes");
            string skippedDir = Path.Combine(tmp, "force-app", "main", "default", "classes", "skipdir");
            string remoteDir = Path.Combine(tmp, ".sf", "orgs", "00D000000000001", "remoteMetadata", "classes");
            Directory.CreateDirectory(skippedDir);
            Directory.CreateDirectory(remoteDir);

            File.WriteAllText(Path.Combine(tmp, ".forceignore"), "force-app/main/default/classes/skipdir/\n");
            string keptCls = Path.Combine(classesDir, "Kept.cls");
            string keptMeta = Path.Combine(classesDir, "Kept.cls-meta.xml");
            File.WriteAllText(keptCls, "public class Kept {}");
            File.WriteAllText(keptMeta, "<ApexClass/>");
            File.WriteAllText(Path.Combine(skippedDir, "Hidden.cls"), "public class Hidden {}");
            File.WriteAllText(Path.Combine(skippedDir, "Hidden.cls-meta.xml"), "<ApexClass/>");
            File.WriteAllText(Path.Combine(remoteDir, "Remote.cls"), "public class Remote {}");
            File.WriteAllText(Path.Combine(remoteDir, "Remote.cls-meta.xml"), "<ApexClass/>");

            var uncached = new FileSystemTreeContainer();
            var cached = new FileSystemTreeContainer();
            using (cached.BeginDirectoryCacheScope())
            {
                _ = cached.ReadDirectory(classesDir);
                Assert.Equal(uncached.Exists(keptCls), cached.Exists(keptCls));
                Assert.Equal(uncached.Exists(Path.Combine(classesDir, "Missing.cls")), cached.Exists(Path.Combine(classesDir, "Missing.cls")));
                Assert.Equal(uncached.Find(TreeFileType.Content, "Kept", classesDir), cached.Find(TreeFileType.Content, "Kept", classesDir));
                Assert.Equal(uncached.Find(TreeFileType.MetadataXml, "Kept", classesDir), cached.Find(TreeFileType.MetadataXml, "Kept", classesDir));
                Assert.Null(cached.Find(TreeFileType.Content, "Missing", classesDir));
            }

            var resolver = new MetadataResolver(useFsForceIgnore: true);
            IReadOnlyList<SourceComponent> components = resolver.GetComponentsFromPath(tmp);

            Assert.Contains(components, c => c.FullName == "Kept");
            Assert.Contains(components, c => c.FullName == "Remote");
            Assert.DoesNotContain(components, c => c.FullName == "Hidden");
            Assert.Contains(resolver.ForceIgnoredPaths, p => string.Equals(p, skippedDir, StringComparison.Ordinal));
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
    public void FileSystemTreeCache_MatchesUncachedSymlinkAndNonExistentDirSemantics()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-symlink-{Guid.NewGuid():N}");
        try
        {
            string classesDir = Path.Combine(tmp, "force-app", "main", "default", "classes");
            string missingDir = Path.Combine(tmp, "does-not-exist");
            Directory.CreateDirectory(classesDir);

            string targetCls = Path.Combine(tmp, "BarTarget.cls");
            string targetDir = Path.Combine(tmp, "RealDir");
            File.WriteAllText(targetCls, "public class Bar {}");
            Directory.CreateDirectory(targetDir);

            string danglingCls = Path.Combine(classesDir, "Foo.cls");
            string danglingMeta = Path.Combine(classesDir, "Foo.cls-meta.xml");
            string validLinkCls = Path.Combine(classesDir, "Bar.cls");
            string validLinkMeta = Path.Combine(classesDir, "Bar.cls-meta.xml");
            string validDirLink = Path.Combine(classesDir, "LinkedDir");

            File.WriteAllText(danglingMeta, "<ApexClass/>");
            File.WriteAllText(validLinkMeta, "<ApexClass/>");

            try
            {
                File.CreateSymbolicLink(danglingCls, Path.Combine(tmp, "MissingTarget.cls"));
                File.CreateSymbolicLink(validLinkCls, targetCls);
                Directory.CreateSymbolicLink(validDirLink, targetDir);
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && ex is UnauthorizedAccessException or IOException)
            {
                return;
            }

            var uncached = new FileSystemTreeContainer();
            var cached = new FileSystemTreeContainer();
            using (cached.BeginDirectoryCacheScope())
            {
                Assert.Empty(cached.ReadDirectory(missingDir));
                Assert.False(cached.Exists(missingDir));

                _ = cached.ReadDirectory(classesDir);
                Assert.Equal(uncached.Exists(danglingCls), cached.Exists(danglingCls));
                Assert.False(cached.Exists(danglingCls));
                Assert.Equal(uncached.IsDirectory(danglingCls), cached.IsDirectory(danglingCls));

                Assert.Equal(uncached.Exists(validLinkCls), cached.Exists(validLinkCls));
                Assert.True(cached.Exists(validLinkCls));
                Assert.Equal(uncached.IsDirectory(validLinkCls), cached.IsDirectory(validLinkCls));
                Assert.False(cached.IsDirectory(validLinkCls));

                Assert.Equal(uncached.Exists(validDirLink), cached.Exists(validDirLink));
                Assert.True(cached.Exists(validDirLink));
                Assert.Equal(uncached.IsDirectory(validDirLink), cached.IsDirectory(validDirLink));
                Assert.True(cached.IsDirectory(validDirLink));

                Assert.Equal(uncached.Exists(danglingMeta), cached.Exists(danglingMeta));
                Assert.True(cached.Exists(danglingMeta));
            }

            IReadOnlyList<SourceComponent> validComponents =
                new MetadataResolver(tree: new FileSystemTreeContainer(), useFsForceIgnore: false)
                    .GetComponentsFromPath(validLinkMeta);
            Assert.Contains(validComponents, c => c.FullName == "Bar" && c.Content == validLinkCls && c.Xml == validLinkMeta);

            Assert.Throws<ExpectedSourceFilesException>(() =>
                new MetadataResolver(tree: new FileSystemTreeContainer(), useFsForceIgnore: false)
                    .GetComponentsFromPath(danglingMeta));
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    private static void WriteZipEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name);
        using Stream stream = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes);
    }
}
