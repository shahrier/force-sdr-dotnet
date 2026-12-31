using System.Text.Json.Serialization;

namespace ForceSdr.Registry;

/// <summary>
/// Native-AOT-compatible <see cref="System.Text.Json"/> source generation context for registry JSON files.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip)]
[JsonSerializable(typeof(MetadataRegistry))]
[JsonSerializable(typeof(RegistryPresetPatch))]
[JsonSerializable(typeof(StandardValueSetRegistry))]
internal sealed partial class RegistryJsonContext : JsonSerializerContext
{
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RegistryPresetPatch
{
    [JsonPropertyName("types")]
    public IReadOnlyDictionary<string, MetadataType>? Types { get; init; }

    [JsonPropertyName("childTypes")]
    public IReadOnlyDictionary<string, string>? ChildTypes { get; init; }

    [JsonPropertyName("suffixes")]
    public IReadOnlyDictionary<string, string>? Suffixes { get; init; }

    [JsonPropertyName("strictDirectoryNames")]
    public IReadOnlyDictionary<string, string>? StrictDirectoryNames { get; init; }
}
