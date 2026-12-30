using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Source adapter for mixed-content metadata types whose content may be a file of any extension or a directory
/// (<c>StaticResource</c>, <c>Document</c>, and base class for bundle/decomposed types).
/// </summary>
public class MixedContentSourceAdapter(
    MetadataType type,
    RegistryAccess registry,
    ForceIgnore forceIgnore,
    ITreeContainer tree)
    : BaseSourceAdapter(type, registry, forceIgnore, tree)
{
    protected override string? GetRootMetadataXmlPath(string trigger)
    {
        if (OwnFolder)
        {
            string componentRoot = TrimPathToContent(trigger);
            if (!Tree.Exists(componentRoot) || !Tree.IsDirectory(componentRoot))
            {
                return null;
            }

            foreach (string entry in Tree.ReadDirectory(componentRoot))
            {
                string fullPath = Path.Combine(componentRoot, entry);
                MetadataXmlInfo? metadata = MetadataPath.ParseMetadataXml(fullPath);
                if (metadata?.Suffix is null)
                {
                    continue;
                }

                if (metadata.Suffix == Type.Suffix
                    || (!string.IsNullOrEmpty(Type.LegacySuffix) && metadata.Suffix == Type.LegacySuffix))
                {
                    return fullPath;
                }
            }

            return Tree.Find(TreeFileType.MetadataXml, MetadataPath.GetFileName(componentRoot), componentRoot);
        }

        return FindMetadataFromContent(trigger);
    }

    protected override SourceComponent? Populate(string trigger, SourceComponent? component, bool isResolvingSource)
    {
        string trimmedPath = TrimPathToContent(trigger);
        string? contentPath = string.Equals(trimmedPath, component?.Xml, StringComparison.Ordinal)
            ? Tree.Find(
                TreeFileType.Content,
                MetadataPath.BaseName(trimmedPath),
                Path.GetDirectoryName(trimmedPath) ?? string.Empty)
            : trimmedPath;

        if (string.IsNullOrEmpty(contentPath) || !Tree.Exists(contentPath))
        {
            throw new ExpectedSourceFilesException(trigger, Type.Name);
        }

        if (component is not null)
        {
            component.Content = contentPath;
            return component;
        }

        string? xmlPath = !string.IsNullOrEmpty(Type.MetaFileSuffix)
            ? Path.Combine(contentPath, Type.MetaFileSuffix)
            : null;

        return new SourceComponent(
            name: MetadataPath.BaseName(contentPath),
            type: Type,
            tree: Tree,
            forceIgnore: ForceIgnore,
            xml: xmlPath,
            content: contentPath);
    }

    /// <summary>
    /// Trims <paramref name="path"/> to the root file or folder of the component's content.
    /// </summary>
    protected string TrimPathToContent(string path)
    {
        string[] parts = MetadataPath.SplitSegments(path);
        int typeFolderIndex = Array.LastIndexOf(parts, Type.DirectoryName);
        int offset = Type.InFolder == true ? 3 : 2;
        if (typeFolderIndex < 0)
        {
            return path;
        }

        int take = Math.Min(parts.Length, typeFolderIndex + offset);
        return string.Join(Path.DirectorySeparatorChar, parts[..take]);
    }

    private string? FindMetadataFromContent(string path)
    {
        string rootContentPath = TrimPathToContent(path);
        string rootTypeDirectory = Path.GetDirectoryName(rootContentPath) ?? string.Empty;
        string contentFullName = MetadataPath.BaseName(rootContentPath);
        return Tree.Find(TreeFileType.MetadataXml, contentFullName, rootTypeDirectory);
    }
}
