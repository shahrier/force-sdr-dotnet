using System.Text.Json.Serialization;

namespace ForceSdr.Registry;

/// <summary>
/// A database of Salesforce metadata types and configuration defining component behavior.
/// Mirrors <c>MetadataRegistry</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MetadataRegistry
{
    [JsonPropertyName("types")]
    public required IReadOnlyDictionary<string, MetadataType> Types { get; init; }

    [JsonPropertyName("suffixes")]
    public required IReadOnlyDictionary<string, string> Suffixes { get; init; }

    [JsonPropertyName("strictDirectoryNames")]
    public required IReadOnlyDictionary<string, string> StrictDirectoryNames { get; init; }

    [JsonPropertyName("childTypes")]
    public required IReadOnlyDictionary<string, string> ChildTypes { get; init; }
}
