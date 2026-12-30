namespace ForceSdr.Resolve;

/// <summary>
/// File classification used when searching a directory inside an <see cref="ITreeContainer"/>.
/// </summary>
public enum TreeFileType
{
    Content,
    MetadataXml
}

/// <summary>
/// Salesforce package layout format.
/// </summary>
public enum MetadataFormat
{
    Source,
    Metadata
}

/// <summary>
/// Abstraction over a file tree (local disk, in-memory virtual tree, or ZIP archive).
/// Mirrors <c>TreeContainer</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public interface ITreeContainer
{
    bool Exists(string fsPath);

    bool IsDirectory(string fsPath);

    IReadOnlyList<string> ReadDirectory(string fsPath);

    byte[] ReadFile(string fsPath);

    Task<byte[]> ReadFileAsync(string fsPath, CancellationToken cancellationToken = default);

    Stream OpenRead(string fsPath);

    string? Find(TreeFileType fileType, string name, string directory);
}

internal static class TreeContainerExtensions
{
    public static string? FindDefault(this ITreeContainer tree, TreeFileType fileType, string name, string directory)
    {
        foreach (string entry in tree.ReadDirectory(directory))
        {
            string fullPath = Path.Combine(directory, entry);
            bool isMetaXml = MetadataPath.ParseMetadataXml(fullPath) is not null;
            bool matchesType = fileType == TreeFileType.MetadataXml ? isMetaXml : !isMetaXml;
            if (matchesType && MetadataPath.BaseName(entry) == name)
            {
                return fullPath;
            }
        }

        return null;
    }
}
