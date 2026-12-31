using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Source adapter for decomposed metadata types (<c>CustomObject</c>, <c>CustomObjectTranslation</c>, etc.).
/// </summary>
public sealed class DecomposedSourceAdapter(
    MetadataType type,
    RegistryAccess registry,
    ForceIgnore forceIgnore,
    ITreeContainer tree)
    : MixedContentSourceAdapter(type, registry, forceIgnore, tree)
{
    protected override bool OwnFolder => true;

    public override bool AllowMetadataWithContent => false;

    public override SourceComponent? GetComponent(string path, bool isResolvingSource = true)
    {
        MetadataXmlInfo? rootMetadata = ParseAsRootMetadataXml(path);
        if (rootMetadata is null)
        {
            string? rootMetadataPath = GetRootMetadataXmlPath(path);
            if (!string.IsNullOrEmpty(rootMetadataPath))
            {
                rootMetadata = MetadataPath.ParseMetadataXml(rootMetadataPath);
            }
        }

        SourceComponent? component = null;
        if (rootMetadata is not null)
        {
            string componentName = !string.IsNullOrEmpty(Type.FolderType)
                ? $"{MetadataPath.ParentName(rootMetadata.Path)}/{rootMetadata.FullName}"
                : rootMetadata.FullName;

            component = new SourceComponent(
                name: componentName,
                type: Type,
                tree: Tree,
                forceIgnore: ForceIgnore,
                xml: rootMetadata.Path);
        }

        return Populate(path, component, isResolvingSource);
    }

    protected override SourceComponent? Populate(string trigger, SourceComponent? component, bool isResolvingSource)
    {
        MetadataXmlInfo? metaXml = MetadataPath.ParseMetadataXml(trigger);
        if (metaXml?.Suffix is not null)
        {
            string pathToContent = TrimPathToContent(trigger);
            string? childTypeId = null;
            bool triggerIsChild = Type.Children?.Suffixes.TryGetValue(metaXml.Suffix, out childTypeId) == true
                && childTypeId is not null;
            string? strategy = Type.Strategies?.Decomposition;

            if (triggerIsChild
                && Type.Children is not null
                && Type.Children.Types.TryGetValue(childTypeId!, out MetadataType? childType))
            {
                if (childType.UnaddressableWithoutParent != true && childType.IsAddressable != false)
                {
                    if (strategy is "folderPerType" or "topLevel" || isResolvingSource)
                    {
                        SourceComponent parent = component ?? new SourceComponent(
                            name: strategy == "folderPerType" ? MetadataPath.BaseName(pathToContent) : pathToContent,
                            type: Type,
                            tree: Tree,
                            forceIgnore: ForceIgnore);
                        parent.Content = pathToContent;

                        return new SourceComponent(
                            name: metaXml.FullName,
                            type: childType,
                            tree: Tree,
                            forceIgnore: ForceIgnore,
                            xml: trigger,
                            parent: parent);
                    }
                }
                else if (component is null && childType.IsAddressable == false)
                {
                    // For presets like decomposePermissionSet where child files are non-addressable,
                    // return the parent component even if the root .permissionset-meta.xml is absent.
                    return new SourceComponent(
                        name: MetadataPath.BaseName(pathToContent),
                        type: Type,
                        tree: Tree,
                        forceIgnore: ForceIgnore,
                        content: pathToContent);
                }
            }
            else if (component is null)
            {
                throw new TypeInferenceException(
                    trigger,
                    $"Unexpected child metadata [{trigger}] found for parent type [{Type.Name}]");
            }

            if (component is not null)
            {
                component.Content = pathToContent;
            }
        }

        return component;
    }
}
