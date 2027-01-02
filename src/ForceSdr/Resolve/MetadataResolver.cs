using System.Text;
using ForceSdr.Registry;
using ForceSdr.Resolve.Adapters;

namespace ForceSdr.Resolve;

/// <summary>
/// Resolves Salesforce metadata files and directories into <see cref="SourceComponent"/> graphs.
/// Mirrors <c>MetadataResolver</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class MetadataResolver
{
    private static readonly string[] ContentAsMetadataTypes =
    [
        "DigitalExperience",
        "ExperiencePropertyTypeBundle",
        "LightningTypeBundle",
        "ContentTypeBundle",
        "UiWidgetBundle",
    ];

    private readonly RegistryAccess _registry;
    private readonly ITreeContainer _tree;
    private readonly SourceAdapterFactory _adapterFactory;
    private readonly Dictionary<string, ISourceAdapter> _adapterCache = new(StringComparer.Ordinal);
    private readonly bool _useFsForceIgnore;
    private readonly ForceIgnore? _explicitForceIgnore;
    private readonly HashSet<string> _forceIgnoredPaths = new(StringComparer.Ordinal);
    private ForceIgnore _forceIgnore = ForceIgnore.Empty;

    public MetadataResolver(
        RegistryAccess? registry = null,
        ITreeContainer? tree = null,
        bool useFsForceIgnore = true)
    {
        _registry = registry ?? new RegistryAccess();
        _tree = tree ?? new FileSystemTreeContainer();
        _adapterFactory = new SourceAdapterFactory(_registry, _tree);
        _useFsForceIgnore = useFsForceIgnore;
    }

    public MetadataResolver(
        RegistryAccess? registry,
        ITreeContainer? tree,
        ForceIgnore forceIgnore)
    {
        ArgumentNullException.ThrowIfNull(forceIgnore);

        _registry = registry ?? new RegistryAccess();
        _tree = tree ?? new FileSystemTreeContainer();
        _adapterFactory = new SourceAdapterFactory(_registry, _tree);
        _useFsForceIgnore = false;
        _explicitForceIgnore = forceIgnore;
    }

    public IReadOnlySet<string> ForceIgnoredPaths => _forceIgnoredPaths;

    /// <summary>
    /// Resolves metadata component(s) from a file or directory path.
    /// </summary>
    public IReadOnlyList<SourceComponent> GetComponentsFromPath(
        string fsPath,
        Func<SourceComponent, bool>? inclusiveFilter = null)
    {
        ArgumentNullException.ThrowIfNull(fsPath);

        if (Path.AltDirectorySeparatorChar != Path.DirectorySeparatorChar)
        {
            fsPath = fsPath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        }

        if (_tree is FileSystemTreeContainer fsTree)
        {
            using IDisposable _ = fsTree.BeginDirectoryCacheScope();
            return ResolveComponentsFromPath(fsPath, inclusiveFilter);
        }

        return ResolveComponentsFromPath(fsPath, inclusiveFilter);
    }

    private IReadOnlyList<SourceComponent> ResolveComponentsFromPath(
        string fsPath,
        Func<SourceComponent, bool>? inclusiveFilter)
    {
        if (!_tree.Exists(fsPath))
        {
            throw new TypeInferenceException(fsPath, $"{fsPath}: File or folder not found");
        }

        _forceIgnore = _explicitForceIgnore
            ?? (_useFsForceIgnore ? ForceIgnore.FindAndCreate(fsPath) : ForceIgnore.Empty);
        _adapterCache.Clear();

        if (_tree.IsDirectory(fsPath) && !ResolveDirectoryAsComponent(fsPath))
        {
            return GetComponentsFromPathRecursive(fsPath, inclusiveFilter);
        }

        SourceComponent? component = ResolveComponent(fsPath, isResolvingSource: true);
        return component is not null ? [component] : [];
    }

    private List<SourceComponent> GetComponentsFromPathRecursive(
        string dir,
        Func<SourceComponent, bool>? inclusiveFilter)
    {
        var dirQueue = new List<string>();
        var components = new List<SourceComponent>();
        var ignore = new HashSet<string>(StringComparer.Ordinal);

        if (!_tree.IsDirectory(dir) && _forceIgnore.Denies(dir, isDirectory: false))
        {
            return components;
        }

        IReadOnlyList<string> rawEntries = _tree.ReadDirectory(dir);
        var entries = new List<(string FullPath, bool IsDirectory)>(rawEntries.Count);
        foreach (string entry in rawEntries)
        {
            string fullPath = Path.Combine(dir, entry);
            entries.Add((fullPath, _tree.IsDirectory(fullPath)));
        }

        // Process directories before files so parent components are discovered before nested files.
        entries.Sort(static (a, b) => a.IsDirectory == b.IsDirectory ? 0 : (a.IsDirectory ? -1 : 1));

        foreach ((string fsPath, bool isDir) in entries)
        {
            if (ignore.Contains(fsPath))
            {
                continue;
            }

            if (isDir)
            {
                if (ResolveDirectoryAsComponent(fsPath))
                {
                    if (_tree.ReadDirectory(fsPath).Count == 0)
                    {
                        continue;
                    }

                    SourceComponent? component = ResolveComponent(fsPath, isResolvingSource: true);
                    if (component is not null && (inclusiveFilter is null || inclusiveFilter(component)))
                    {
                        components.Add(component);
                        if (!string.IsNullOrEmpty(component.Xml))
                        {
                            ignore.Add(component.Xml);
                        }
                    }
                }
                else if (_forceIgnore.Denies(fsPath, isDirectory: true))
                {
                    _forceIgnoredPaths.Add(fsPath);
                }
                else
                {
                    dirQueue.Add(fsPath);
                }
            }
            else if (IsMetadata(fsPath))
            {
                SourceComponent? component = ResolveComponent(fsPath, isResolvingSource: false);
                if (component is null)
                {
                    continue;
                }

                if (inclusiveFilter is null || inclusiveFilter(component))
                {
                    components.Add(component);
                    if (!string.IsNullOrEmpty(component.Content))
                    {
                        ignore.Add(component.Content);
                    }
                }
                else
                {
                    foreach (SourceComponent child in component.GetChildren())
                    {
                        if (inclusiveFilter(child))
                        {
                            components.Add(child);
                        }
                    }
                }

                string parentDir = Path.GetDirectoryName(fsPath) ?? string.Empty;
                string typeDir = MetadataPath.GetFileName(
                    component.Type.InFolder == true
                        ? (Path.GetDirectoryName(parentDir) ?? string.Empty)
                        : parentDir);

                if (component.Type.StrictDirectoryName == true && typeDir != component.Type.DirectoryName)
                {
                    bool hasEnrichments = _registry.GetEnrichmentTypes()
                        .Any(t => t.Enrichment?.TargetDirectory == component.Type.DirectoryName);

                    if (hasEnrichments)
                    {
                        foreach (string queued in dirQueue)
                        {
                            if (MetadataPath.GetFileName(queued) == "enrichments")
                            {
                                components.AddRange(GetComponentsFromPathRecursive(queued, inclusiveFilter));
                            }
                        }
                    }

                    return components;
                }
            }
        }

        foreach (string queued in dirQueue)
        {
            components.AddRange(GetComponentsFromPathRecursive(queued, inclusiveFilter));
        }

        return components;
    }

    private SourceComponent? ResolveComponent(string fsPath, bool isResolvingSource)
    {
        bool isDir = _tree.IsDirectory(fsPath);
        if (_forceIgnore.Denies(fsPath, isDir))
        {
            _forceIgnoredPaths.Add(fsPath);
            return null;
        }

        MetadataType? type = ResolveType(fsPath);
        if (type is not null)
        {
            if (!_adapterCache.TryGetValue(type.Id, out ISourceAdapter? adapter))
            {
                adapter = _adapterFactory.GetAdapter(type, _forceIgnore);
                _adapterCache[type.Id] = adapter;
            }
            bool shouldResolve = isResolvingSource
                || MetadataPath.ParseMetadataXml(fsPath) is not null
                || !ParseAsContentMetadataXml(fsPath)
                || !adapter.AllowMetadataWithContent;

            return shouldResolve ? adapter.GetComponent(fsPath, isResolvingSource) : null;
        }

        if (IsProbablyPackageManifest(fsPath))
        {
            return null;
        }

        throw new TypeInferenceException(fsPath, $"{fsPath}: Could not infer a metadata type");
    }

    private bool ResolveDirectoryAsComponent(string dirPath)
    {
        MetadataType? type = ResolveType(dirPath);
        if (type is null)
        {
            return false;
        }

        string[] parts = MetadataPath.SplitSegments(dirPath);
        int folderOffset = type.InFolder == true ? 2 : 1;
        int typeDirIndex = Array.LastIndexOf(parts, type.DirectoryName);
        if (typeDirIndex < 0
            || parts.Length - folderOffset <= typeDirIndex
            || _tree.ReadDirectory(dirPath).Contains(type.DirectoryName, StringComparer.Ordinal)
            || type.Children is not null)
        {
            return false;
        }

        return true;
    }

    private bool IsMetadata(string fsPath) =>
        MetadataPath.ParseMetadataXml(fsPath) is not null
        || ParseAsContentMetadataXml(fsPath)
        || ParseAsFolderMetadataXml(fsPath) is not null
        || ParseAsMetadata(fsPath) is not null
        || ResolveEnrichmentType(fsPath) is not null;

    private MetadataType? ResolveType(string fsPath)
    {
        // Attempt 1: strict directory types
        MetadataType? resolved = ResolveTypeFromStrictFolder(fsPath);

        // Attempt 1.5: enrichment files under an enrichments folder
        resolved ??= ResolveEnrichmentType(fsPath);

        // Attempt 2: -meta.xml suffix lookup
        if (resolved is null)
        {
            MetadataXmlInfo? parsedMeta = MetadataPath.ParseMetadataXml(fsPath);
            if (!string.IsNullOrEmpty(parsedMeta?.Suffix))
            {
                resolved = _registry.GetTypeBySuffix(parsedMeta.Suffix);
            }
        }

        // Attempt 2.5: folder-style -meta.xml file (e.g. email/MyFolder-meta.xml)
        if (resolved is null)
        {
            string? folderDir = ParseAsFolderMetadataXml(fsPath);
            if (!string.IsNullOrEmpty(folderDir))
            {
                resolved = _registry.FindType(t => t.DirectoryName == folderDir && t.InFolder != true);
            }
        }

        // Attempt 3: extension as suffix
        if (resolved is null)
        {
            resolved = _registry.GetTypeBySuffix(MetadataPath.ExtName(fsPath));
            if (resolved?.StrictDirectoryName == true
                && !MetadataPath.SplitSegments(fsPath).Contains(resolved.DirectoryName, StringComparer.Ordinal))
            {
                resolved = null;
            }
        }

        // Attempt 4: special content-as-metadata types
        if (resolved is null)
        {
            string? metadataName = ParseAsMetadata(fsPath);
            if (!string.IsNullOrEmpty(metadataName))
            {
                resolved = _registry.GetTypeByName(metadataName);
            }
        }

        return resolved;
    }

    private MetadataType? ResolveTypeFromStrictFolder(string fsPath)
    {
        string[] parts = MetadataPath.SplitSegments(fsPath);
        string parentDir = MetadataPath.ParentName(fsPath);

        foreach (MetadataType type in _registry.GetStrictFolderTypes())
        {
            if (!parts.Contains(type.DirectoryName, StringComparer.Ordinal))
            {
                continue;
            }

            if (type.InFolder == true && parentDir == type.DirectoryName)
            {
                continue;
            }

            if (IsMixedContentOrBundle(type)
                || SuffixMatches(type, fsPath)
                || ChildSuffixMatches(type, fsPath)
                || LegacySuffixMatches(type, fsPath))
            {
                return type;
            }
        }

        return null;
    }

    private MetadataType? ResolveEnrichmentType(string fsPath)
    {
        string dir = Path.GetDirectoryName(fsPath) ?? string.Empty;
        string[] reversed = MetadataPath.SplitSegments(dir).Reverse().ToArray();
        if (reversed.Length < 3 || reversed[1] != "enrichments")
        {
            return null;
        }

        string enrichmentDir = reversed[0];
        string ownerOrTarget = reversed[2];
        string? sourceTarget = reversed.Length >= 4 ? reversed[3] : null;

        MetadataType? type = _registry.GetEnrichmentType(ownerOrTarget, enrichmentDir)
            ?? (sourceTarget is not null ? _registry.GetEnrichmentType(sourceTarget, enrichmentDir) : null);

        return type is not null && type.Suffix == MetadataPath.ExtName(fsPath) ? type : null;
    }

    private bool ParseAsContentMetadataXml(string fsPath)
    {
        MetadataType? suffixType = _registry.GetTypeBySuffix(MetadataPath.ExtName(fsPath));
        if (suffixType is null)
        {
            return false;
        }

        if (MetadataPath.SplitSegments(fsPath).Contains(suffixType.DirectoryName, StringComparer.Ordinal))
        {
            return true;
        }

        return ResolveTypeFromStrictFolder(fsPath) is not null;
    }

    private string? ParseAsFolderMetadataXml(string fsPath)
    {
        MetadataXmlInfo? folderMeta = MetadataPath.ParseFolderMetadataXmlStrict(fsPath);
        if (folderMeta is null)
        {
            return null;
        }

        string[] parts = MetadataPath.SplitSegments(fsPath);
        if (parts.Length <= 1)
        {
            return null;
        }

        string[] pathWithoutFile = parts[..^1];
        string? matched = null;
        foreach (MetadataType folderType in _registry.GetFolderContentTypes())
        {
            if (pathWithoutFile.Contains(folderType.DirectoryName, StringComparer.Ordinal))
            {
                matched = folderType.DirectoryName;
                break;
            }
        }

        return matched;
    }

    private string? ParseAsMetadata(string fsPath)
    {
        if (_tree.IsDirectory(fsPath))
        {
            return null;
        }

        string[] parts = MetadataPath.SplitSegments(fsPath);
        foreach (string typeName in ContentAsMetadataTypes)
        {
            MetadataType type = _registry.GetTypeByName(typeName);
            if (parts.Contains(type.DirectoryName, StringComparer.Ordinal))
            {
                return type.Name;
            }
        }

        return null;
    }

    private bool IsProbablyPackageManifest(string fsPath)
    {
        if (!fsPath.EndsWith(".xml", StringComparison.Ordinal)
            || fsPath.EndsWith(MetadataPath.MetaXmlSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        if (fsPath.EndsWith("package.xml", StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            byte[] bytes = _tree.ReadFile(fsPath);
            string text = Encoding.UTF8.GetString(bytes);
            return text.Contains("<Package xmlns", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool ChildSuffixMatches(MetadataType type, string fsPath)
    {
        if (type.Children is null)
        {
            return false;
        }

        foreach (MetadataType childType in type.Children.Types.Values)
        {
            if (SuffixMatches(childType, fsPath) || LegacySuffixMatches(childType, fsPath))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SuffixMatches(MetadataType type, string fsPath) =>
        !string.IsNullOrEmpty(type.Suffix)
        && (fsPath.EndsWith(type.Suffix, StringComparison.Ordinal)
            || fsPath.EndsWith($"{type.Suffix}{MetadataPath.MetaXmlSuffix}", StringComparison.Ordinal));

    private static bool LegacySuffixMatches(MetadataType type, string fsPath) =>
        !string.IsNullOrEmpty(type.LegacySuffix)
        && (fsPath.EndsWith(type.LegacySuffix, StringComparison.Ordinal)
            || fsPath.EndsWith($"{type.LegacySuffix}{MetadataPath.MetaXmlSuffix}", StringComparison.Ordinal));

    private static bool IsMixedContentOrBundle(MetadataType type) =>
        type.Strategies?.Adapter is "mixedContent" or "bundle" or "uiBundles" or "computeApp";
}
