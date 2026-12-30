using System.Text.Json;
using ForceSdr.Registry;
using Xunit;

namespace ForceSdr.Tests;

public sealed class EmbeddedRegistryTests
{
    [Fact]
    public void MetadataRegistryStream_IsNonEmptyAndValidJson()
    {
        using Stream stream = EmbeddedRegistryData.OpenMetadataRegistryStream();
        Assert.True(stream.Length > 0);

        using JsonDocument document = JsonDocument.Parse(stream);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        Assert.True(document.RootElement.TryGetProperty("types", out JsonElement types));
        Assert.Equal(JsonValueKind.Object, types.ValueKind);
    }

    [Fact]
    public void StandardValueSetRegistryStream_IsNonEmptyAndValidJson()
    {
        using Stream stream = EmbeddedRegistryData.OpenStandardValueSetRegistryStream();
        Assert.True(stream.Length > 0);

        using JsonDocument document = JsonDocument.Parse(stream);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        Assert.True(document.RootElement.TryGetProperty("fullnames", out JsonElement fullNames));
        Assert.Equal(JsonValueKind.Array, fullNames.ValueKind);
        Assert.True(fullNames.GetArrayLength() > 0);
    }
}
