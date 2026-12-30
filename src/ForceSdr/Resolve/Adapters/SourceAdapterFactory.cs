using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Creates the appropriate <see cref="ISourceAdapter"/> for a <see cref="MetadataType"/>.
/// </summary>
public sealed class SourceAdapterFactory
{
    private readonly RegistryAccess _registry;
    private readonly ITreeContainer _tree;

    public SourceAdapterFactory(RegistryAccess registry, ITreeContainer tree)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(tree);

        _registry = registry;
        _tree = tree;
    }

    public ISourceAdapter GetAdapter(MetadataType type, ForceIgnore? forceIgnore = null)
    {
        ArgumentNullException.ThrowIfNull(type);

        ForceIgnore ignore = forceIgnore ?? ForceIgnore.Empty;
        string? adapterId = type.Strategies?.Adapter;

        return adapterId switch
        {
            "bundle" => new BundleSourceAdapter(type, _registry, ignore, _tree),
            "decomposed" => new DecomposedSourceAdapter(type, _registry, ignore, _tree),
            "matchingContentFile" => new MatchingContentSourceAdapter(type, _registry, ignore, _tree),
            "mixedContent" => new MixedContentSourceAdapter(type, _registry, ignore, _tree),
            "uiBundles" => new UiBundlesSourceAdapter(type, _registry, ignore, _tree),
            "default" or null => new DefaultSourceAdapter(type, _registry, ignore, _tree),
            _ => throw new NotSupportedException(
                $"Source adapter '{adapterId}' for metadata type '{type.Name}' is not implemented in ForceSdr.")
        };
    }
}
