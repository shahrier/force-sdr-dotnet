using System.IO.Compression;

namespace ForceSdr.Resolve;

/// <summary>
/// An <see cref="ITreeContainer"/> backed by a <see cref="ZipArchive"/> without extracting files to disk.
/// All internal keys use POSIX forward slashes.
/// </summary>
public sealed class ZipTreeContainer : ITreeContainer
{
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _directories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _dirChildren = new(StringComparer.Ordinal);

    public ZipTreeContainer(ZipArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);

        _archive = archive;
        _directories.Add(".");

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            bool isDirEntry = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            string normalized = NormalizeZipPath(entry.FullName);

            if (string.IsNullOrEmpty(normalized) || normalized == ".")
            {
                continue;
            }

            if (isDirEntry)
            {
                AddDirectoryAndAncestors(normalized);
            }
            else
            {
                _files[normalized] = entry;
                AddChildToParent(normalized);
                string parent = GetPosixParent(normalized);
                if (!string.IsNullOrEmpty(parent) && parent != ".")
                {
                    AddDirectoryAndAncestors(parent);
                }
            }
        }
    }

    public bool Exists(string fsPath)
    {
        string key = NormalizeZipPath(fsPath);
        return key == "." || _directories.Contains(key) || _files.ContainsKey(key);
    }

    public bool IsDirectory(string fsPath)
    {
        string key = NormalizeZipPath(fsPath);
        if (key == "." || _directories.Contains(key))
        {
            return true;
        }

        if (_files.ContainsKey(key))
        {
            return false;
        }

        throw new TypeInferenceException(fsPath, $"{fsPath}: File or folder not found");
    }

    public IReadOnlyList<string> ReadDirectory(string fsPath)
    {
        string key = NormalizeZipPath(fsPath);
        if (key != "." && !_directories.Contains(key))
        {
            throw new IOException($"{fsPath}: path is not a directory");
        }

        return _dirChildren.TryGetValue(key, out List<string>? children) ? children : [];
    }

    public byte[] ReadFile(string fsPath)
    {
        using Stream stream = OpenRead(fsPath);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public async Task<byte[]> ReadFileAsync(string fsPath, CancellationToken cancellationToken = default)
    {
        await using Stream stream = OpenRead(fsPath);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        return ms.ToArray();
    }

    public Stream OpenRead(string fsPath)
    {
        string key = NormalizeZipPath(fsPath);
        if (!_files.TryGetValue(key, out ZipArchiveEntry? entry))
        {
            throw new FileNotFoundException($"{fsPath}: expected a file path", fsPath);
        }

        return entry.Open();
    }

    public string? Find(TreeFileType fileType, string name, string directory)
    {
        string normalizedDir = NormalizeZipPath(directory);
        foreach (string entry in ReadDirectory(normalizedDir))
        {
            string fullPath = normalizedDir == "." ? entry : $"{normalizedDir}/{entry}";
            bool isMetaXml = MetadataPath.ParseMetadataXml(fullPath) is not null;
            bool matchesType = fileType == TreeFileType.MetadataXml ? isMetaXml : !isMetaXml;
            if (matchesType && MetadataPath.BaseName(entry) == name)
            {
                return fullPath;
            }
        }

        return null;
    }

    private void AddDirectoryAndAncestors(string dirPath)
    {
        string current = dirPath;
        while (!string.IsNullOrEmpty(current) && current != ".")
        {
            if (!_directories.Add(current))
            {
                return;
            }

            AddChildToParent(current);
            current = GetPosixParent(current);
        }
    }

    private void AddChildToParent(string path)
    {
        string parent = GetPosixParent(path);
        string name = GetPosixBaseName(path);

        if (!_dirChildren.TryGetValue(parent, out List<string>? children))
        {
            children = [];
            _dirChildren[parent] = children;
        }

        if (!children.Contains(name, StringComparer.Ordinal))
        {
            children.Add(name);
        }
    }

    private static string NormalizeZipPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path == ".")
        {
            return ".";
        }

        string posix = path.Replace('\\', '/');
        if (posix.Contains('\0', StringComparison.Ordinal))
        {
            throw new TypeInferenceException(path, $"{path}: ZIP path must not contain null characters");
        }

        if (posix.StartsWith('/') || (posix.Length >= 2 && char.IsLetter(posix[0]) && posix[1] == ':'))
        {
            throw new TypeInferenceException(path, $"{path}: ZIP path must be relative");
        }

        string[] rawSegments = posix.Split('/');
        var stack = new List<string>(rawSegments.Length);

        foreach (string segment in rawSegments)
        {
            if (string.IsNullOrEmpty(segment) || segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                throw new TypeInferenceException(path, $"{path}: ZIP path must not contain '..' segments");
            }

            stack.Add(segment);
        }

        return stack.Count == 0 ? "." : string.Join('/', stack);
    }

    private static string GetPosixParent(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? "." : path[..slash];
    }

    private static string GetPosixBaseName(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }
}
