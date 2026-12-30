using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Source adapter for metadata types with a single content file and matching <c>-meta.xml</c> pair
/// (<c>ApexClass</c>, <c>ApexTrigger</c>, <c>EmailTemplate</c>, etc.).
/// </summary>
public sealed class MatchingContentSourceAdapter(
    MetadataType type,
    RegistryAccess registry,
    ForceIgnore forceIgnore,
    ITreeContainer tree)
    : BaseSourceAdapter(type, registry, forceIgnore, tree)
{
    protected override string? GetRootMetadataXmlPath(string trigger) =>
        $"{trigger}{MetadataPath.MetaXmlSuffix}";

    protected override SourceComponent? Populate(string trigger, SourceComponent? component, bool isResolvingSource)
    {
        if (component is null)
        {
            throw new ExpectedSourceFilesException(trigger, Type.Name);
        }

        string? sourcePath = null;
        if (string.Equals(component.Xml, trigger, StringComparison.Ordinal))
        {
            int suffixIndex = trigger.LastIndexOf(MetadataPath.MetaXmlSuffix, StringComparison.Ordinal);
            if (suffixIndex >= 0)
            {
                string candidate = trigger[..suffixIndex];
                if (Tree.Exists(candidate))
                {
                    sourcePath = candidate;
                }
            }
        }
        else if (Registry.GetTypeBySuffix(MetadataPath.ExtName(trigger)) == Type)
        {
            sourcePath = trigger;
        }

        if (string.IsNullOrEmpty(sourcePath))
        {
            throw new ExpectedSourceFilesException(trigger, Type.Name);
        }

        if (ForceIgnore.Denies(sourcePath, isDirectory: false))
        {
            throw new UnexpectedForceIgnoreException(
                sourcePath,
                trigger,
                $"{Type.Name} metadata types require source files, but {sourcePath} is forceignored.");
        }

        component.Content = sourcePath;
        return component;
    }
}
