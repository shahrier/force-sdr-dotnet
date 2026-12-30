using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Source adapter for multi-file bundle types (<c>LightningComponentBundle</c>, <c>AuraDefinitionBundle</c>, etc.).
/// </summary>
public class BundleSourceAdapter(
    MetadataType type,
    RegistryAccess registry,
    ForceIgnore forceIgnore,
    ITreeContainer tree)
    : MixedContentSourceAdapter(type, registry, forceIgnore, tree)
{
    protected override bool OwnFolder => true;

    protected override SourceComponent? Populate(string trigger, SourceComponent? component, bool isResolvingSource)
    {
        if (Tree.IsDirectory(trigger))
        {
            if (Tree.ReadDirectory(trigger).Count == 0)
            {
                return null;
            }
        }
        else if (component is null)
        {
            string componentRoot = TrimPathToContent(trigger);
            if (!Tree.Exists(componentRoot) || !Tree.IsDirectory(componentRoot))
            {
                // Stray file sitting directly inside the type folder (e.g. lwc/README.md).
                return null;
            }
        }

        return base.Populate(trigger, component, isResolvingSource);
    }
}
