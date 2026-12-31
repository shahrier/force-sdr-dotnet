using System.IO.Compression;
using System.Text;
using ForceSdr.Collections;
using ForceSdr.Convert;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class PresetUnitTests
{
    [Fact]
    public void RegistryPresets_LoadsGaPresetsAndAliasesAndProjectSfdxJson()
    {
        // GA preset + Beta2 alias produce identical effective registry overrides
        RegistryAccess labelsGa = RegistryAccess.WithPresets(RegistryPresets.DecomposeCustomLabels);
        RegistryAccess labelsAlias = RegistryAccess.WithPresets(RegistryPresets.DecomposeCustomLabelsBeta2);

        Assert.Equal("decomposedLabels", labelsGa.GetTypeByName("CustomLabel").Strategies?.Transformer);
        Assert.Equal("customlabel", labelsGa.GetTypeBySuffix("label")?.Id);
        Assert.Equal("decomposedLabels", labelsAlias.GetTypeByName("CustomLabel").Strategies?.Transformer);
        Assert.False(labelsGa.Registry.ChildTypes.ContainsKey("customlabel"));

        RegistryAccess psGa = RegistryAccess.WithPresets(RegistryPresets.DecomposePermissionSet);
        RegistryAccess psAlias = RegistryAccess.WithPresets(RegistryPresets.DecomposePermissionSetBeta2);
        Assert.Equal("decomposedPermissionSet", psGa.GetTypeByName("PermissionSet").Strategies?.Transformer);
        Assert.Equal("decomposed", psGa.GetTypeByName("PermissionSet").Strategies?.Adapter);
        Assert.Equal("decomposedPermissionSet", psAlias.GetTypeByName("PermissionSet").Strategies?.Transformer);

        // Unknown preset throws ArgumentException
        Assert.Throws<ArgumentException>(() => RegistryAccess.WithPresets("notARealPreset"));

        // Auto-load from ancestor sfdx-project.json
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-preset-proj-{Guid.NewGuid():N}");
        try
        {
            string nested = Path.Combine(tmp, "force-app", "main", "default");
            Directory.CreateDirectory(nested);
            File.WriteAllText(
                Path.Combine(tmp, "sfdx-project.json"),
                """
                {
                  "packageDirectories": [{ "path": "force-app", "default": true }],
                  "sourceApiVersion": "68.0",
                  "sourceBehaviorOptions": ["decomposeCustomLabels", "decomposePermissionSet"]
                }
                """);

            RegistryAccess fromProj = RegistryAccess.FromProjectDirectory(nested);
            Assert.Equal("decomposedLabels", fromProj.GetTypeByName("CustomLabel").Strategies?.Transformer);
            Assert.Equal("decomposedPermissionSet", fromProj.GetTypeByName("PermissionSet").Strategies?.Transformer);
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
    public void DecomposedCustomLabels_RoundTripsSourceToMdapiAndBackWithMerge()
    {
        RegistryAccess registry = RegistryAccess.WithPresets(RegistryPresets.DecomposeCustomLabels);
        var converter = new MetadataConverter(registry);

        VirtualTreeContainer sourceTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/labels/Zeta.label-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <CustomLabel xmlns="http://soap.sforce.com/2006/04/metadata">
                    <fullName>Zeta</fullName>
                    <value>Last</value>
                </CustomLabel>
                """,
            ["/src/labels/Alpha.label-meta.xml"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <CustomLabel xmlns="http://soap.sforce.com/2006/04/metadata">
                    <fullName>Alpha</fullName>
                    <value>First</value>
                </CustomLabel>
                """
        });

        ComponentSet sourceSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = sourceTree,
            Registry = registry,
            UseFsForceIgnore = false
        });

        ConvertResult mdapiZip = converter.Convert(sourceSet, MetadataFormat.Metadata, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.NotNull(mdapiZip.ZipBuffer);
        using var ms = new MemoryStream(mdapiZip.ZipBuffer, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry? labelsEntry = archive.GetEntry("labels/CustomLabels.labels");
        Assert.NotNull(labelsEntry);

        string labelsXml;
        using (var reader = new StreamReader(labelsEntry.Open(), Encoding.UTF8))
        {
            labelsXml = reader.ReadToEnd();
        }

        // Recomposed CustomLabels.labels must sort entries alphabetically by fullName
        int alphaIdx = labelsXml.IndexOf("<fullName>Alpha</fullName>", StringComparison.Ordinal);
        int zetaIdx = labelsXml.IndexOf("<fullName>Zeta</fullName>", StringComparison.Ordinal);
        Assert.True(alphaIdx > 0 && zetaIdx > alphaIdx);

        // MDAPI -> Source splits back into individual .label-meta.xml files
        var zipTree = new ZipTreeContainer(archive);
        ComponentSet mdapiSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["."],
            Tree = zipTree,
            Registry = registry,
            UseFsForceIgnore = false
        });

        ConvertResult backToSource = converter.Convert(mdapiSet, MetadataFormat.Source, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });
        Assert.Contains("main/default/labels/Alpha.label-meta.xml", backToSource.WrittenFiles);
        Assert.Contains("main/default/labels/Zeta.label-meta.xml", backToSource.WrittenFiles);

        // Merge into split package directory updates existing Alpha in pkg-a and places new Beta in default dir
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-declabels-merge-{Guid.NewGuid():N}");
        try
        {
            string pkgA = Path.Combine(tmp, "pkg-a", "labels");
            string defaultDir = Path.Combine(tmp, "force-app");
            Directory.CreateDirectory(pkgA);
            Directory.CreateDirectory(defaultDir);

            string alphaPath = Path.Combine(pkgA, "Alpha.label-meta.xml");
            File.WriteAllText(alphaPath,
                "<CustomLabel xmlns=\"http://soap.sforce.com/2006/04/metadata\"><fullName>Alpha</fullName><value>Old</value></CustomLabel>");

            ComponentSet localSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = [Path.Combine(tmp, "pkg-a")],
                Registry = registry,
                UseFsForceIgnore = false
            });

            VirtualTreeContainer incomingTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
            {
                ["/md/labels/CustomLabels.labels"] =
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <CustomLabels xmlns="http://soap.sforce.com/2006/04/metadata">
                        <labels><fullName>Alpha</fullName><value>Updated</value></labels>
                        <labels><fullName>Beta</fullName><value>BrandNew</value></labels>
                    </CustomLabels>
                    """
            });
            ComponentSet incomingSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = ["/md"],
                Tree = incomingTree,
                Registry = registry,
                UseFsForceIgnore = false
            });

            converter.Convert(incomingSet, MetadataFormat.Source, new ConvertOutputOptions
            {
                Type = ConvertOutputType.Merge,
                DefaultDirectory = defaultDir,
                MergeWith = localSet
            });

            Assert.Contains("<value>Updated</value>", File.ReadAllText(alphaPath), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(defaultDir, "main", "default", "labels", "Beta.label-meta.xml")));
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
    public void DecomposedPermissionSet_RoundTripsTopLevelAndObjectSettingsWithStandardPrefixStripping()
    {
        RegistryAccess registry = RegistryAccess.WithPresets(RegistryPresets.DecomposePermissionSet);
        var converter = new MetadataConverter(registry);

        VirtualTreeContainer mdapiTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/md/permissionsets/Ops.permissionset"] =
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <PermissionSet xmlns="http://soap.sforce.com/2006/04/metadata">
                    <hasActivationRequired>false</hasActivationRequired>
                    <label>Ops</label>
                    <classAccesses>
                        <apexClass>OrderService</apexClass>
                        <enabled>true</enabled>
                    </classAccesses>
                    <userPermissions>
                        <enabled>true</enabled>
                        <name>ApiEnabled</name>
                    </userPermissions>
                    <fieldPermissions>
                        <editable>true</editable>
                        <field>Account.Custom_Flag__c</field>
                        <readable>true</readable>
                    </fieldPermissions>
                    <objectPermissions>
                        <allowCreate>true</allowCreate>
                        <allowDelete>false</allowDelete>
                        <allowEdit>true</allowEdit>
                        <allowRead>true</allowRead>
                        <modifyAllRecords>false</modifyAllRecords>
                        <object>Account</object>
                        <viewAllRecords>false</viewAllRecords>
                    </objectPermissions>
                    <recordTypeVisibilities>
                        <recordType>Account.Partner</recordType>
                        <visible>true</visible>
                    </recordTypeVisibilities>
                    <tabSettings>
                        <tab>standard-Account</tab>
                        <visibility>Visible</visibility>
                    </tabSettings>
                </PermissionSet>
                """
        });

        ComponentSet mdapiSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/md"],
            Tree = mdapiTree,
            Registry = registry,
            UseFsForceIgnore = false
        });

        ConvertResult decomposedZip = converter.Convert(mdapiSet, MetadataFormat.Source, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.Contains("main/default/permissionsets/Ops/Ops.permissionset-meta.xml", decomposedZip.WrittenFiles);
        Assert.Contains("main/default/permissionsets/Ops/Ops.classAccess-meta.xml", decomposedZip.WrittenFiles);
        Assert.Contains("main/default/permissionsets/Ops/Ops.userPermission-meta.xml", decomposedZip.WrittenFiles);
        Assert.Contains("main/default/permissionsets/Ops/objectSettings/Account.objectSettings-meta.xml", decomposedZip.WrittenFiles);

        // Verify standard-Account was stripped and merged into Account.objectSettings-meta.xml
        Assert.NotNull(decomposedZip.ZipBuffer);
        using var srcMs = new MemoryStream(decomposedZip.ZipBuffer, writable: false);
        using var srcZip = new ZipArchive(srcMs, ZipArchiveMode.Read);
        ZipArchiveEntry? acctEntry = srcZip.GetEntry("main/default/permissionsets/Ops/objectSettings/Account.objectSettings-meta.xml");
        Assert.NotNull(acctEntry);
        using (var reader = new StreamReader(acctEntry.Open(), Encoding.UTF8))
        {
            string acctXml = reader.ReadToEnd();
            Assert.Contains("<fieldPermissions>", acctXml, StringComparison.Ordinal);
            Assert.Contains("<objectPermissions>", acctXml, StringComparison.Ordinal);
            Assert.Contains("<recordTypeVisibilities>", acctXml, StringComparison.Ordinal);
            Assert.Contains("<tab>standard-Account</tab>", acctXml, StringComparison.Ordinal);
        }

        // Recompose back to MDAPI .permissionset
        var srcTree = new ZipTreeContainer(srcZip);
        ComponentSet recomposedSource = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["main/default"],
            Tree = srcTree,
            Registry = registry,
            UseFsForceIgnore = false
        });

        ConvertResult recomposedMdapi = converter.Convert(recomposedSource, MetadataFormat.Metadata, new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip
        });

        Assert.NotNull(recomposedMdapi.ZipBuffer);
        using var mdMs = new MemoryStream(recomposedMdapi.ZipBuffer, writable: false);
        using var mdZip = new ZipArchive(mdMs, ZipArchiveMode.Read);
        ZipArchiveEntry? psEntry = mdZip.GetEntry("permissionsets/Ops.permissionset");
        Assert.NotNull(psEntry);
        using var psReader = new StreamReader(psEntry.Open(), Encoding.UTF8);
        string psXml = psReader.ReadToEnd();
        Assert.Contains("<label>Ops</label>", psXml, StringComparison.Ordinal);
        Assert.Contains("<apexClass>OrderService</apexClass>", psXml, StringComparison.Ordinal);
        Assert.Contains("<name>ApiEnabled</name>", psXml, StringComparison.Ordinal);
        Assert.Contains("<field>Account.Custom_Flag__c</field>", psXml, StringComparison.Ordinal);
        Assert.Contains("<object>Account</object>", psXml, StringComparison.Ordinal);
        Assert.Contains("<recordType>Account.Partner</recordType>", psXml, StringComparison.Ordinal);
        Assert.Contains("<tab>standard-Account</tab>", psXml, StringComparison.Ordinal);
    }
}
