using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Default source adapter for single XML metadata files (<c>Flow</c>, <c>PermissionSet</c>, <c>Layout</c>, <c>FlexiPage</c>, etc.).
/// </summary>
public sealed class DefaultSourceAdapter(
    MetadataType type,
    RegistryAccess registry,
    ForceIgnore forceIgnore,
    ITreeContainer tree)
    : BaseSourceAdapter(type, registry, forceIgnore, tree)
{
    public override bool AllowMetadataWithContent => false;

    protected override string? GetRootMetadataXmlPath(string trigger) => trigger;

    protected override SourceComponent? Populate(string trigger, SourceComponent? component, bool isResolvingSource) =>
        component;
}
