using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class CollectionsUnitTests
{
    [Fact]
    public void ResolveApiVersion_DefaultsTo68AndRespectsPrecedenceAndComputeAppFloor()
    {
        var registry = new RegistryAccess();
        var set = new ComponentSet(registry);
        Assert.Equal("68.0", ComponentSet.DefaultApiVersion);
        Assert.Equal("68.0", set.ResolveApiVersion());

        set.ApiVersion = "65.0";
        Assert.Equal("65.0", set.ResolveApiVersion());

        set.SourceApiVersion = "66.0";
        Assert.Equal("66.0", set.ResolveApiVersion());

        set.Add(new MetadataMember("MyApp", "ComputeApp"));
        Assert.Equal("68.0", set.ResolveApiVersion());
    }

    [Fact]
    public void Has_SupportsEncodedDecodedWildcardParentAndPartialWildcardKeys()
    {
        var registry = new RegistryAccess();
        MetadataType customObject = registry.GetTypeByName("CustomObject");
        MetadataType customField = registry.GetTypeByName("CustomField");
        MetadataType layout = registry.GetTypeByName("Layout");

        var set = new ComponentSet(
        [
            new MetadataMember("Contact-Contact Layout %28Active%29", "Layout"),
            new MetadataMember("*", "ApexClass"),
            new MetadataMember("Account", "CustomObject"),
            new MetadataMember("Case.*", "CustomField"),
            new MetadataMember("Order__c.Bad%ZZ", "CustomField")
        ], registry);

        Assert.True(set.Has(new MetadataComponent("Contact-Contact Layout (Active)", layout)));
        Assert.True(set.Has(new MetadataComponent("Contact-Contact Layout %28Active%29", layout)));
        Assert.True(set.Has(new MetadataMember("AnyService", "ApexClass")));
        Assert.True(set.Has(new MetadataMember("Order__c.Bad%ZZ", "CustomField")));

        var account = new SourceComponent("Account", customObject);
        var accountField = new SourceComponent("Tier__c", customField, parent: account);
        Assert.True(set.Has(accountField));

        var caseObj = new SourceComponent("Case", customObject);
        var caseField = new SourceComponent("Code__c", customField, parent: caseObj);
        Assert.True(set.Has(caseField));

        var oppObj = new SourceComponent("Opportunity", customObject);
        var oppField = new SourceComponent("Stage__c", customField, parent: oppObj);
        Assert.False(set.Has(oppField));
    }

    [Fact]
    public void GetPackageXml_RespectsSupportsWildcardAndNameRules()
    {
        var set = new ComponentSet(
        [
            new MetadataMember("*", "CustomObject"),
            new MetadataMember("Account", "CustomObject"),
            new MetadataMember("*", "PermissionSet"),
            new MetadataMember("Support_Agent", "PermissionSet")
        ]);

        PackageManifest manifest = set.GetManifestObject();
        PackageTypeMembers permSets = Assert.Single(manifest.Types, t => t.Name == "PermissionSet");
        Assert.Equal(["*"], permSets.Members);

        PackageTypeMembers objects = Assert.Single(manifest.Types, t => t.Name == "CustomObject");
        Assert.Equal(["*", "Account"], objects.Members);
    }

    [Fact]
    public void GetPackageXml_OmitsEmptyDecomposedParentUnlessForRetrieve()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/proj/objects/Account/Account.object-meta.xml"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><CustomObject xmlns=\"http://soap.sforce.com/2006/04/metadata\"/>",
            ["/proj/objects/Account/fields/Code__c.field-meta.xml"] =
                "<CustomField xmlns=\"http://soap.sforce.com/2006/04/metadata\"><fullName>Code__c</fullName><type>Text</type></CustomField>"
        });

        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/proj"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        PackageManifest deployManifest = set.GetManifestObject();
        Assert.DoesNotContain(deployManifest.Types, t => t.Name == "CustomObject");
        Assert.Contains(deployManifest.Types, t => t.Name == "CustomField" && t.Members.Contains("Account.Code__c"));

        set.ForRetrieve = true;
        PackageManifest retrieveManifest = set.GetManifestObject();
        Assert.Contains(retrieveManifest.Types, t => t.Name == "CustomObject" && t.Members.Contains("Account"));
    }

    [Fact]
    public void AddWithoutManifestEntry_KeepsSourceComponentWhileOmittingFromManifest()
    {
        var registry = new RegistryAccess();
        var sc = new SourceComponent("Helper", registry.GetTypeByName("ApexClass"), xml: "/proj/classes/Helper.cls-meta.xml");
        var set = new ComponentSet(registry);

        set.AddWithoutManifestEntry(sc);
        Assert.True(set.IsWithoutManifestEntry(sc));
        Assert.Single(set.GetSourceComponents());
        Assert.Empty(set.GetManifestObject().Types);
    }

    [Fact]
    public void Add_ReclassifiesReusedSourceComponentAcrossDestructiveAndConstructiveSets()
    {
        var registry = new RegistryAccess();
        var component = new SourceComponent("LegacyService", registry.GetTypeByName("ApexClass"));
        var set = new ComponentSet(registry);

        set.Add(component, DestructiveChangesType.Pre);
        Assert.Equal([DestructiveChangesType.Pre], set.GetTypesOfDestructiveChanges());
        Assert.True(component.IsMarkedForDelete);

        set.Add(component, DestructiveChangesType.Post);
        Assert.Equal([DestructiveChangesType.Post], set.GetTypesOfDestructiveChanges());
        Assert.Contains("LegacyService", set.GetPackageXml(4, DestructiveChangesType.Post));
        Assert.DoesNotContain("LegacyService", set.GetPackageXml(4, DestructiveChangesType.Pre));

        set.Add(component);
        Assert.Empty(set.GetTypesOfDestructiveChanges());
        Assert.False(component.IsMarkedForDelete);
        Assert.Null(component.DestructiveChangesType);
        Assert.Contains("LegacyService", set.GetPackageXml());

        set.Add(component, DestructiveChangesType.Post);
        Assert.Equal([DestructiveChangesType.Post], set.GetTypesOfDestructiveChanges());
        Assert.True(component.IsMarkedForDelete);
        Assert.Equal(DestructiveChangesType.Post, component.DestructiveChangesType);
        Assert.Contains("LegacyService", set.GetPackageXml(4, DestructiveChangesType.Post));
        Assert.DoesNotContain("LegacyService", set.GetPackageXml());

        // File-backed SourceComponent (with Xml/Content) reclassifying Constructive -> Post -> Constructive
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/proj/classes/FileSvc.cls"] = "public class FileSvc {}",
            ["/proj/classes/FileSvc.cls-meta.xml"] = "<ApexClass/>"
        });
        SourceComponent fileBacked = Assert.Single(
            new MetadataResolver(registry, tree, useFsForceIgnore: false).GetComponentsFromPath("/proj/classes/FileSvc.cls"));

        var fileSet = new ComponentSet(registry);
        fileSet.Add(fileBacked);
        Assert.Contains("FileSvc", fileSet.GetPackageXml());
        Assert.Empty(fileSet.GetTypesOfDestructiveChanges());

        fileSet.Add(fileBacked, DestructiveChangesType.Post);
        Assert.Equal([DestructiveChangesType.Post], fileSet.GetTypesOfDestructiveChanges());
        Assert.Contains("FileSvc", fileSet.GetPackageXml(4, DestructiveChangesType.Post));
        Assert.DoesNotContain("FileSvc", fileSet.GetPackageXml());

        fileSet.Add(fileBacked);
        Assert.Empty(fileSet.GetTypesOfDestructiveChanges());
        Assert.False(fileBacked.IsMarkedForDelete);
        Assert.Null(fileBacked.DestructiveChangesType);
        Assert.Contains("FileSvc", fileSet.GetPackageXml());
    }

    [Fact]
    public void Add_ReclassifyingSplitPackageComponentPreservesSiblingConstructiveEntry()
    {
        var registry = new RegistryAccess();
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/pkg1/classes/Shared.cls"] = "public class Shared {}",
            ["/pkg1/classes/Shared.cls-meta.xml"] = "<ApexClass/>",
            ["/pkg2/classes/Shared.cls"] = "public class Shared {}",
            ["/pkg2/classes/Shared.cls-meta.xml"] = "<ApexClass/>"
        });

        var resolver = new MetadataResolver(registry, tree, useFsForceIgnore: false);
        SourceComponent pkg1 = Assert.Single(resolver.GetComponentsFromPath("/pkg1/classes/Shared.cls"));
        SourceComponent pkg2 = Assert.Single(resolver.GetComponentsFromPath("/pkg2/classes/Shared.cls"));

        var set = new ComponentSet(registry);
        set.Add(pkg1);
        set.Add(pkg2);
        Assert.Equal(2, set.GetSourceComponents(new MetadataMember("Shared", "ApexClass")).Count);

        set.Add(pkg2, DestructiveChangesType.Post);

        Assert.Equal([DestructiveChangesType.Post], set.GetTypesOfDestructiveChanges());
        Assert.Contains("Shared", set.GetPackageXml());
        Assert.Contains("Shared", set.GetPackageXml(4, DestructiveChangesType.Post));
        Assert.False(pkg1.IsMarkedForDelete);
        Assert.True(pkg2.IsMarkedForDelete);
    }

    [Fact]
    public void GetComponentFilenames_FindsTopLevelAndChildFiles()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/proj/classes/Svc.cls"] = "public class Svc {}",
            ["/proj/classes/Svc.cls-meta.xml"] = "<ApexClass/>",
            ["/proj/objects/Order__c/Order__c.object-meta.xml"] = "<CustomObject><label>Order</label></CustomObject>",
            ["/proj/objects/Order__c/fields/Total__c.field-meta.xml"] = "<CustomField><fullName>Total__c</fullName></CustomField>"
        });

        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/proj"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        IReadOnlyList<string> apexFiles = set.GetComponentFilenames(new MetadataMember("Svc", "ApexClass"))
            .Select(p => p.Replace('\\', '/'))
            .ToList();
        Assert.Contains("/proj/classes/Svc.cls", apexFiles);
        Assert.Contains("/proj/classes/Svc.cls-meta.xml", apexFiles);

        IReadOnlyList<string> fieldFiles = set.GetComponentFilenames(new MetadataMember("Order__c.Total__c", "CustomField"))
            .Select(p => p.Replace('\\', '/'))
            .ToList();
        Assert.Single(fieldFiles, "/proj/objects/Order__c/fields/Total__c.field-meta.xml");
    }

    [Fact]
    public void SplitPackageDirectories_RetainsMultipleSourceComponentsUnderSameMember()
    {
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/pkg1/classes/Shared.cls"] = "public class Shared {}",
            ["/pkg1/classes/Shared.cls-meta.xml"] = "<ApexClass/>",
            ["/pkg2/classes/Shared.cls"] = "public class Shared {}",
            ["/pkg2/classes/Shared.cls-meta.xml"] = "<ApexClass/>"
        });

        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/pkg1", "/pkg2"],
            Tree = tree,
            UseFsForceIgnore = false
        });

        Assert.Equal(2, set.Count);
        Assert.Equal(2, set.GetSourceComponents(new MetadataMember("Shared", "ApexClass")).Count);
        Assert.Single(Assert.Single(set.GetManifestObject().Types).Members);
    }

    [Fact]
    public void ManifestResolver_RejectsDtdMalformedXmlAndEmptyTypeName()
    {
        var resolver = new ManifestResolver();

        Assert.Throws<InvalidManifestException>(() =>
            resolver.Parse("<!DOCTYPE Package><Package xmlns=\"http://soap.sforce.com/2006/04/metadata\"><version>68.0</version></Package>"));

        Assert.Throws<InvalidManifestException>(() =>
            resolver.Parse("<Package><types>"));

        Assert.Throws<InvalidManifestException>(() =>
            resolver.Parse("<Package xmlns=\"http://soap.sforce.com/2006/04/metadata\"><types><members>Foo</members><name></name></types><version>68.0</version></Package>"));
    }
}
