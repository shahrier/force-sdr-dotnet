using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Source adapter for <c>UIBundle</c> components.
/// Ensures <c>&lt;appName&gt;.uibundle-meta.xml</c> exists and points <see cref="SourceComponent.Xml"/> to it.
/// </summary>
public sealed class UiBundlesSourceAdapter(
    MetadataType type,
    RegistryAccess registry,
    ForceIgnore forceIgnore,
    ITreeContainer tree)
    : BundleSourceAdapter(type, registry, forceIgnore, tree)
{
    protected override SourceComponent? Populate(string trigger, SourceComponent? component, bool isResolvingSource)
    {
        SourceComponent? source = base.Populate(trigger, component, isResolvingSource);
        if (string.IsNullOrEmpty(source?.Content))
        {
            return source;
        }

        string appName = MetadataPath.BaseName(source.Content);
        string expectedXmlPath = Path.Combine(source.Content, $"{appName}.uibundle-meta.xml");
        if (!Tree.Exists(expectedXmlPath))
        {
            throw new ExpectedSourceFilesException(expectedXmlPath, Type.Name);
        }

        if (string.Equals(source.Xml, expectedXmlPath, StringComparison.Ordinal))
        {
            return source;
        }

        return new SourceComponent(
            name: appName,
            type: source.Type,
            tree: Tree,
            forceIgnore: ForceIgnore,
            xml: expectedXmlPath,
            content: source.Content,
            parent: source.Parent,
            parentType: source.ParentType);
    }
}
