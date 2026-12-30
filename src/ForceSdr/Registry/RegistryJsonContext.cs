using System.Text.Json.Serialization;

namespace ForceSdr.Registry;

/// <summary>
/// Native-AOT-compatible <see cref="System.Text.Json"/> source generation context for registry JSON files.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip)]
[JsonSerializable(typeof(MetadataRegistry))]
[JsonSerializable(typeof(StandardValueSetRegistry))]
internal sealed partial class RegistryJsonContext : JsonSerializerContext
{
}
