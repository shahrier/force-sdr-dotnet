namespace ForceSdr.Resolve;

/// <summary>
/// An <see cref="ITreeContainer"/> backed by the local filesystem via <see cref="System.IO"/>.
/// Supports scoped directory-listing caching so a single resolve pass reads each directory once.
/// </summary>
public sealed class FileSystemTreeContainer : ITreeContainer
{
    private readonly string? _cwd;
    private Dictionary<string, DirectoryCacheEntry>? _cache;
    private int _cacheDepth;

    public FileSystemTreeContainer(string? cwd = null)
    {
        _cwd = cwd;
    }

    /// <summary>
    /// Opens a directory-listing cache scope for the duration of a resolve pass.
    /// Nested scopes share the same cache until the outermost scope is disposed.
    /// </summary>
    public IDisposable BeginDirectoryCacheScope()
    {
        if (_cacheDepth == 0)
        {
            _cache = new Dictionary<string, DirectoryCacheEntry>(StringComparer.Ordinal);
        }

        _cacheDepth++;
        return new CacheScope(this);
    }

    public bool Exists(string fsPath)
    {
        string full = ResolvePath(fsPath);
        if (_cache is not null && !EndsWithSeparator(full))
        {
            if (_cache.TryGetValue(full, out DirectoryCacheEntry? selfEntry))
            {
                return selfEntry.DirectoryExists;
            }

            string? parent = Path.GetDirectoryName(full);
            if (parent is not null && _cache.TryGetValue(parent, out DirectoryCacheEntry? entry))
            {
                string name = Path.GetFileName(full);
                if (entry.SymlinkNames is not null && entry.SymlinkNames.Contains(name))
                {
                    return ExistsFollowingSymlinks(full);
                }

                return entry.ExistingNonSymlinkNames.Contains(name);
            }
        }

        return ExistsFollowingSymlinks(full);
    }

    public bool IsDirectory(string fsPath)
    {
        string full = ResolvePath(fsPath);
        if (_cache is not null && !EndsWithSeparator(full))
        {
            string? parent = Path.GetDirectoryName(full);
            if (parent is not null && _cache.TryGetValue(parent, out DirectoryCacheEntry? entry))
            {
                string name = Path.GetFileName(full);
                if (entry.IsDirectoryByName.TryGetValue(name, out bool isDir))
                {
                    return isDir;
                }
            }
        }

        return Directory.Exists(full);
    }

    public IReadOnlyList<string> ReadDirectory(string fsPath)
    {
        string full = ResolvePath(fsPath);
        if (_cache is not null)
        {
            if (!_cache.TryGetValue(full, out DirectoryCacheEntry? cached))
            {
                cached = LoadDirectoryEntry(full);
                _cache[full] = cached;
            }

            return cached.Names;
        }

        return LoadDirectoryNames(full);
    }

    public byte[] ReadFile(string fsPath) =>
        File.ReadAllBytes(ResolvePath(fsPath));

    public Task<byte[]> ReadFileAsync(string fsPath, CancellationToken cancellationToken = default) =>
        File.ReadAllBytesAsync(ResolvePath(fsPath), cancellationToken);

    public Stream OpenRead(string fsPath)
    {
        string full = ResolvePath(fsPath);
        if (!ExistsFollowingSymlinks(full))
        {
            throw new FileNotFoundException($"File not found: {fsPath}", full);
        }

        return File.OpenRead(full);
    }

    public string? Find(TreeFileType fileType, string name, string directory)
    {
        if (_cache is not null)
        {
            string full = ResolvePath(directory);
            if (!_cache.TryGetValue(full, out DirectoryCacheEntry? cached))
            {
                cached = LoadDirectoryEntry(full);
                _cache[full] = cached;
            }

            if (!cached.ByBaseName.TryGetValue(name, out List<string>? candidates))
            {
                return null;
            }

            foreach (string entry in candidates)
            {
                string fullPath = Path.Combine(directory, entry);
                bool isMetaXml = MetadataPath.ParseMetadataXml(fullPath) is not null;
                bool matchesType = fileType == TreeFileType.MetadataXml ? isMetaXml : !isMetaXml;
                if (matchesType)
                {
                    return fullPath;
                }
            }

            return null;
        }

        return this.FindDefault(fileType, name, directory);
    }

    private string ResolvePath(string fsPath) =>
        !string.IsNullOrEmpty(_cwd) && !Path.IsPathRooted(fsPath)
            ? Path.Combine(_cwd, fsPath)
            : fsPath;

    private static bool EndsWithSeparator(string path) =>
        path.Length > 0
        && (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar);

    private static bool ExistsFollowingSymlinks(string full)
    {
        if (Directory.Exists(full))
        {
            return true;
        }

        if (!File.Exists(full))
        {
            return false;
        }

        // On .NET 7+, File.Exists returns true for dangling symlinks via lstat fallback.
        // Resolve symlink targets to match Node fs.existsSync and prevent adapters from opening missing targets.
        try
        {
            FileSystemInfo? target = File.ResolveLinkTarget(full, returnFinalTarget: true);
            if (target is null)
            {
                return true;
            }

            return File.Exists(target.FullName) || Directory.Exists(target.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IReadOnlyList<string> LoadDirectoryNames(string fullPath)
    {
        if (!Directory.Exists(fullPath))
        {
            return [];
        }

        try
        {
            var names = new List<string>();
            foreach (string entry in Directory.EnumerateFileSystemEntries(fullPath))
            {
                names.Add(Path.GetFileName(entry));
            }

            return names;
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException)
        {
            return [];
        }
    }

    private static DirectoryCacheEntry LoadDirectoryEntry(string fullPath)
    {
        if (!Directory.Exists(fullPath))
        {
            return DirectoryCacheEntry.Empty;
        }

        try
        {
            var names = new List<string>();
            var existingNonSymlinkNames = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string>? symlinkNames = null;
            var isDirMap = new Dictionary<string, bool>(StringComparer.Ordinal);
            var byBaseName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var dirInfo = new DirectoryInfo(fullPath);

            foreach (FileSystemInfo info in dirInfo.EnumerateFileSystemInfos())
            {
                names.Add(info.Name);
                // Omit symlinks so Exists and IsDirectory follow targets via File.Exists/Directory.Exists.
                if (info.LinkTarget is null)
                {
                    existingNonSymlinkNames.Add(info.Name);
                    isDirMap[info.Name] = info.Attributes.HasFlag(FileAttributes.Directory);
                }
                else
                {
                    symlinkNames ??= new HashSet<string>(StringComparer.Ordinal);
                    symlinkNames.Add(info.Name);
                }

                string baseName = MetadataPath.BaseName(info.Name);
                if (!byBaseName.TryGetValue(baseName, out List<string>? bucket))
                {
                    bucket = [];
                    byBaseName[baseName] = bucket;
                }

                bucket.Add(info.Name);
            }

            return new DirectoryCacheEntry(DirectoryExists: true, names, existingNonSymlinkNames, symlinkNames, isDirMap, byBaseName);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException)
        {
            return DirectoryCacheEntry.Empty;
        }
    }

    private sealed record DirectoryCacheEntry(
        bool DirectoryExists,
        IReadOnlyList<string> Names,
        IReadOnlySet<string> ExistingNonSymlinkNames,
        IReadOnlySet<string>? SymlinkNames,
        IReadOnlyDictionary<string, bool> IsDirectoryByName,
        IReadOnlyDictionary<string, List<string>> ByBaseName)
    {
        public static readonly DirectoryCacheEntry Empty =
            new(DirectoryExists: false, [], new HashSet<string>(StringComparer.Ordinal), null, new Dictionary<string, bool>(StringComparer.Ordinal), new Dictionary<string, List<string>>(StringComparer.Ordinal));
    }

    private sealed class CacheScope(FileSystemTreeContainer owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            owner._cacheDepth--;
            if (owner._cacheDepth == 0)
            {
                owner._cache = null;
            }
        }
    }
}
