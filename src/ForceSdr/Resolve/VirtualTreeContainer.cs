using System.Text;

namespace ForceSdr.Resolve;

/// <summary>
/// An in-memory <see cref="ITreeContainer"/> useful for unit testing and virtual metadata graphs.
/// </summary>
public sealed class VirtualTreeContainer : ITreeContainer
{
    private readonly Dictionary<string, HashSet<string>> _directories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public VirtualTreeContainer()
    {
    }

    /// <summary>
    /// Builds a virtual tree from a map of file paths to raw bytes.
    /// </summary>
    public static VirtualTreeContainer FromFiles(IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var tree = new VirtualTreeContainer();
        foreach ((string rawPath, byte[] data) in files)
        {
            tree.AddFile(rawPath, data);
        }

        return tree;
    }

    /// <summary>
    /// Builds a virtual tree from a map of file paths to UTF-8 text contents.
    /// </summary>
    public static VirtualTreeContainer FromTextFiles(IReadOnlyDictionary<string, string> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var tree = new VirtualTreeContainer();
        foreach ((string rawPath, string text) in files)
        {
            tree.AddFile(rawPath, Encoding.UTF8.GetBytes(text));
        }

        return tree;
    }

    /// <summary>
    /// Builds a virtual tree from file paths with empty file contents.
    /// </summary>
    public static VirtualTreeContainer FromFilePaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var tree = new VirtualTreeContainer();
        foreach (string path in paths)
        {
            tree.AddFile(path, []);
        }

        return tree;
    }

    public void AddFile(string fsPath, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(fsPath);
        ArgumentNullException.ThrowIfNull(data);

        string normalized = Normalize(fsPath);
        _files[normalized] = data;
        EnsureAncestors(normalized);
    }

    public void AddDirectory(string fsPath)
    {
        ArgumentNullException.ThrowIfNull(fsPath);

        string normalized = Normalize(fsPath);
        if (!_directories.ContainsKey(normalized))
        {
            _directories[normalized] = new HashSet<string>(StringComparer.Ordinal);
        }

        EnsureAncestors(normalized);
    }

    public bool Exists(string fsPath)
    {
        string normalized = Normalize(fsPath);
        return _directories.ContainsKey(normalized) || _files.ContainsKey(normalized);
    }

    public bool IsDirectory(string fsPath)
    {
        string normalized = Normalize(fsPath);
        if (_directories.ContainsKey(normalized))
        {
            return true;
        }

        if (_files.ContainsKey(normalized))
        {
            return false;
        }

        throw new TypeInferenceException(fsPath, $"{fsPath}: File or folder not found");
    }

    public IReadOnlyList<string> ReadDirectory(string fsPath)
    {
        string normalized = Normalize(fsPath);
        if (!_directories.TryGetValue(normalized, out HashSet<string>? children))
        {
            throw new IOException($"{fsPath}: path is not a directory");
        }

        var result = new List<string>(children.Count);
        foreach (string child in children)
        {
            result.Add(MetadataPath.GetFileName(child));
        }

        return result;
    }

    public byte[] ReadFile(string fsPath)
    {
        string normalized = Normalize(fsPath);
        if (!_files.TryGetValue(normalized, out byte[]? data))
        {
            throw new FileNotFoundException($"{fsPath}: File or folder not found", fsPath);
        }

        return data;
    }

    public Task<byte[]> ReadFileAsync(string fsPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ReadFile(fsPath));
    }

    public Stream OpenRead(string fsPath) =>
        new MemoryStream(ReadFile(fsPath), writable: false);

    public string? Find(TreeFileType fileType, string name, string directory) =>
        this.FindDefault(fileType, name, directory);

    private void EnsureAncestors(string normalizedPath)
    {
        string current = normalizedPath;
        while (true)
        {
            int lastSep = current.LastIndexOf(Path.DirectorySeparatorChar);
            if (lastSep < 0)
            {
                break;
            }

            string parent = lastSep == 0 ? Path.DirectorySeparatorChar.ToString() : current[..lastSep];
            if (!_directories.TryGetValue(parent, out HashSet<string>? children))
            {
                children = new HashSet<string>(StringComparer.Ordinal);
                _directories[parent] = children;
            }

            children.Add(current);

            if (lastSep == 0)
            {
                break;
            }

            current = parent;
        }
    }

    private static string Normalize(string fsPath)
    {
        string normalized = fsPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (normalized.Length > 1)
        {
            normalized = normalized.TrimEnd(Path.DirectorySeparatorChar);
        }

        return normalized;
    }
}
