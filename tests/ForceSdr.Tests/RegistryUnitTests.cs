using ForceSdr.Registry;
using Xunit;

namespace ForceSdr.Tests;

public sealed class RegistryUnitTests
{
    [Fact]
    public void TryGetTypeByName_ReturnsTrueForKnownTypeAndAliasAndChild()
    {
        var access = new RegistryAccess();

        Assert.True(access.TryGetTypeByName("  ApexClass  ", out MetadataType? apex));
        Assert.Equal("apexclass", apex.Id);

        Assert.True(access.TryGetTypeByName("EmailTemplateFolder", out MetadataType? aliasTarget));
        Assert.Equal("emailfolder", aliasTarget.Id);

        Assert.True(access.TryGetTypeByName("CustomField", out MetadataType? field));
        Assert.Equal("customfield", field.Id);
    }

    [Fact]
    public void TryGetTypeByName_ReturnsFalseWithoutThrowingForMissingType()
    {
        var access = new RegistryAccess();

        Assert.False(access.TryGetTypeByName("DoesNotExist", out MetadataType? missing));
        Assert.Null(missing);
    }

    [Fact]
    public void GetTypeByName_ThrowsMissingMetadataTypeExceptionForUnknownType()
    {
        var access = new RegistryAccess();

        var ex = Assert.Throws<MissingMetadataTypeException>(() => access.GetTypeByName("UnknownMetaType"));
        Assert.Equal("UnknownMetaType", ex.TypeName);
        Assert.Null(ex.ParentTypeId);
    }

    [Fact]
    public void GetTypeByName_ThrowsWithParentInfoForDanglingChildType()
    {
        var customRegistry = new MetadataRegistry
        {
            Types = new Dictionary<string, MetadataType>
            {
                ["parent"] = new MetadataType
                {
                    Id = "parent",
                    Name = "Parent",
                    DirectoryName = "parents"
                }
            },
            Suffixes = new Dictionary<string, string>(),
            StrictDirectoryNames = new Dictionary<string, string>(),
            ChildTypes = new Dictionary<string, string>
            {
                ["orphan"] = "parent"
            }
        };

        var access = new RegistryAccess(customRegistry);

        var ex = Assert.Throws<MissingMetadataTypeException>(() => access.GetTypeByName("Orphan"));
        Assert.Equal("parent", ex.ParentTypeId);
        Assert.Equal("orphan", ex.TypeName);
        Assert.False(access.TryGetTypeByName("Orphan", out _));
    }

    [Fact]
    public void CustomRegistryConstructor_ReplacesDefaultRegistry()
    {
        var customRegistry = new MetadataRegistry
        {
            Types = new Dictionary<string, MetadataType>
            {
                ["customonly"] = new MetadataType
                {
                    Id = "customonly",
                    Name = "CustomOnly",
                    DirectoryName = "customOnly",
                    Suffix = "co"
                }
            },
            Suffixes = new Dictionary<string, string>
            {
                ["co"] = "customonly"
            },
            StrictDirectoryNames = new Dictionary<string, string>(),
            ChildTypes = new Dictionary<string, string>()
        };

        var access = new RegistryAccess(customRegistry);

        Assert.Equal("customonly", access.GetTypeByName("CustomOnly").Id);
        Assert.Equal("customonly", access.GetTypeBySuffix("co")?.Id);
        Assert.Throws<MissingMetadataTypeException>(() => access.GetTypeByName("ApexClass"));
        Assert.Null(access.GetTypeBySuffix("cls"));
    }

    [Fact]
    public void StandardValueSets_ContainsKnownNamesAndRespectsComparison()
    {
        var access = new RegistryAccess();

        Assert.True(access.StandardValueSets.Contains("AccountType"));
        Assert.True(access.StandardValueSets.Contains("Industry"));
        Assert.False(access.StandardValueSets.Contains("accounttype"));
        Assert.True(access.StandardValueSets.Contains("accounttype", StringComparison.OrdinalIgnoreCase));
        Assert.False(access.StandardValueSets.Contains("NotAStandardValueSet"));
    }
}
