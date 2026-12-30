using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Collections;

/// <summary>
/// Options for constructing a <see cref="ComponentSet"/> from filesystem or virtual source paths.
/// </summary>
public sealed class FromSourceOptions
{
    public required IReadOnlyList<string> FsPaths { get; init; }

    public RegistryAccess? Registry { get; init; }

    public ITreeContainer? Tree { get; init; }

    public ComponentSet? Include { get; init; }

    public IReadOnlyList<string>? FsDeletePaths { get; init; }

    public bool UseFsForceIgnore { get; init; } = true;

    public ForceIgnore? ForceIgnore { get; init; }
}

/// <summary>
/// Options for constructing a <see cref="ComponentSet"/> from a manifest XML file.
/// </summary>
public sealed class FromManifestOptions
{
    public required string ManifestPath { get; init; }

    public RegistryAccess? Registry { get; init; }

    public ITreeContainer? Tree { get; init; }

    public IReadOnlyList<string>? ResolveSourcePaths { get; init; }

    public bool ForceAddWildcards { get; init; }

    public string? DestructivePre { get; init; }

    public string? DestructivePost { get; init; }

    public bool UseFsForceIgnore { get; init; } = true;

    public ForceIgnore? ForceIgnore { get; init; }
}
