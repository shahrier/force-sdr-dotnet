using ForceSdr.Registry;

namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Shared base implementation for source adapters.
/// Mirrors <c>BaseSourceAdapter</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public abstract class BaseSourceAdapter : ISourceAdapter
{
    protected BaseSourceAdapter(
        MetadataType type,
        RegistryAccess registry,
        ForceIgnore forceIgnore,
        ITreeContainer tree)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(forceIgnore);
        ArgumentNullException.ThrowIfNull(tree);

        Type = type;
        Registry = registry;
        ForceIgnore = forceIgnore;
        Tree = tree;
    }

    public MetadataType Type { get; }

    protected RegistryAccess Registry { get; }

    protected ForceIgnore ForceIgnore { get; }

    protected ITreeContainer Tree { get; }

    protected virtual bool OwnFolder => false;

    public virtual bool AllowMetadataWithContent => true;

    public virtual SourceComponent? GetComponent(string path, bool isResolvingSource = true)
    {
        MetadataXmlInfo? rootMetadata = ParseAsRootMetadataXml(path);
        if (rootMetadata is null)
        {
            string? rootMetadataPath = GetRootMetadataXmlPath(path);
            if (!string.IsNullOrEmpty(rootMetadataPath))
            {
                rootMetadata = ParseMetadataXml(rootMetadataPath);
            }
        }

        if (rootMetadata is not null && ForceIgnore.Denies(rootMetadata.Path, isDirectory: false))
        {
            throw new UnexpectedForceIgnoreException(
                rootMetadata.Path,
                path,
                $"Metadata xml file {rootMetadata.Path} is forceignored but is required for {path}.");
        }

        SourceComponent? component = null;
        if (rootMetadata is not null)
        {
            string name = CalculateName(rootMetadata);
            MetadataType? parentType = !string.IsNullOrEmpty(Type.FolderType)
                ? Registry.GetTypeByName(Type.FolderType)
                : null;

            component = new SourceComponent(
                name: name,
                type: Type,
                tree: Tree,
                forceIgnore: ForceIgnore,
                xml: rootMetadata.Path,
                parentType: parentType);
        }

        return Populate(path, component, isResolvingSource);
    }

    protected abstract string? GetRootMetadataXmlPath(string trigger);

    protected abstract SourceComponent? Populate(string trigger, SourceComponent? component, bool isResolvingSource);

    protected MetadataXmlInfo? ParseAsRootMetadataXml(string path)
    {
        MetadataXmlInfo? metaXml = ParseMetadataXml(path);
        if (metaXml is not null)
        {
            if (Type.StrictDirectoryName == true)
            {
                string parentPath = Path.GetDirectoryName(path) ?? string.Empty;
                string typeDirPath = Type.InFolder == true
                    ? (Path.GetDirectoryName(parentPath) ?? string.Empty)
                    : parentPath;
                string typeDirName = MetadataPath.GetFileName(typeDirPath);
                bool nameMatchesParent = MetadataPath.GetFileName(parentPath) == metaXml.FullName;
                bool inTypeDir = typeDirName == Type.DirectoryName;
                bool suffixMatchesRoot = metaXml.Suffix == Type.Suffix
                    || (!string.IsNullOrEmpty(Type.LegacySuffix) && metaXml.Suffix == Type.LegacySuffix);

                return suffixMatchesRoot && (nameMatchesParent || inTypeDir) ? metaXml : null;
            }

            return metaXml;
        }

        MetadataXmlInfo? folderMetadataXml = MetadataPath.ParseFolderMetadataXmlStrict(path);
        if (folderMetadataXml is not null)
        {
            return folderMetadataXml;
        }

        return !AllowMetadataWithContent ? ParseAsContentMetadataXml(path) : null;
    }

    protected virtual MetadataXmlInfo? ParseMetadataXml(string path) =>
        MetadataPath.ParseMetadataXml(path);

    private MetadataXmlInfo? ParseAsContentMetadataXml(string path)
    {
        if (Type.InFolder == true)
        {
            string? fullName = MetadataPath.ParseNestedFullName(path, Type.DirectoryName);
            if (!string.IsNullOrEmpty(fullName) && !string.IsNullOrEmpty(Type.Suffix))
            {
                return new MetadataXmlInfo(fullName, Type.Suffix, path);
            }
        }

        string parentPath = Path.GetDirectoryName(path) ?? string.Empty;
        string[] parts = MetadataPath.SplitSegments(parentPath);
        int typeFolderIndex = Array.LastIndexOf(parts, Type.DirectoryName);
        int allowedIndex = Type.FolderType == Type.Id ? parts.Length - 2 : parts.Length - 1;
        if (typeFolderIndex != allowedIndex)
        {
            return null;
        }

        string fileName = MetadataPath.GetFileName(path);
        int dotIndex = fileName.LastIndexOf('.');
        if (dotIndex > 0 && dotIndex < fileName.Length - 1)
        {
            string suffix = fileName[(dotIndex + 1)..];
            if (suffix == Type.Suffix)
            {
                return new MetadataXmlInfo(fileName[..dotIndex], suffix, path);
            }
        }

        return null;
    }

    private string CalculateName(MetadataXmlInfo rootMetadata)
    {
        if (!string.IsNullOrEmpty(Type.FolderContentType) || Type.InFolder == true)
        {
            return MetadataPath.ParseNestedFullName(rootMetadata.Path, Type.DirectoryName)
                ?? throw new InvalidOperationException(
                    $"Unable to calculate fullName from component at path: {rootMetadata.Path} ({Type.Name})");
        }

        if (string.IsNullOrEmpty(Type.FolderType))
        {
            return rootMetadata.FullName;
        }

        MetadataType grandparentType = Registry.GetTypeByName(Type.FolderType);
        if (!string.IsNullOrEmpty(grandparentType.FolderType) && grandparentType.FolderType != Type.Id)
        {
            string[] splits = MetadataPath.SplitSegments(rootMetadata.Path);
            int idx = Array.IndexOf(splits, grandparentType.DirectoryName);
            if (idx >= 0 && idx + 1 < splits.Length)
            {
                return $"{splits[idx + 1]}.{rootMetadata.FullName}";
            }
        }

        if (grandparentType.FolderType == Type.Id)
        {
            return rootMetadata.FullName;
        }

        throw new InvalidOperationException(
            $"Unable to calculate fullName from path: {rootMetadata.Path} ({Type.Name})");
    }
}
