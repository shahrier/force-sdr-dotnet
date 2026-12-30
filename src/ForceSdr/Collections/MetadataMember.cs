using ForceSdr.Registry;

namespace ForceSdr.Collections;

/// <summary>
/// Specifies whether destructive changes execute before or after constructive deployment changes.
/// </summary>
public enum DestructiveChangesType
{
    Pre,
    Post
}

/// <summary>
/// Common contract for both manifest-only metadata references and source-backed <see cref="Resolve.SourceComponent"/> instances.
/// </summary>
public interface IMetadataComponent
{
    string FullName { get; }

    MetadataType Type { get; }
}

/// <summary>
/// Lightweight immutable metadata component reference (typically parsed from a manifest or constructed directly).
/// </summary>
public sealed record MetadataComponent(string FullName, MetadataType Type) : IMetadataComponent;

/// <summary>
/// String-typed metadata member identifier (<c>FullName</c> + metadata <c>TypeName</c>).
/// </summary>
public sealed record MetadataMember(string FullName, string TypeName);
