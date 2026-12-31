using System.Text.RegularExpressions;
using ForceSdr.Registry;

namespace ForceSdr.Resolve;

/// <summary>
/// Parsed metadata XML file information (<c>&lt;fullName&gt;.&lt;suffix&gt;-meta.xml</c>).
/// </summary>
public sealed record MetadataXmlInfo(string FullName, string? Suffix, string Path);

/// <summary>
/// Path parsing and relative path calculation helpers matching <c>utils/path.ts</c> in SDR.
/// </summary>
public static partial class MetadataPath
{
    public const string MetaXmlSuffix = "-meta.xml";

    public static readonly string DefaultPackageRootSfdx =
        Path.Combine("main", "default");

    [GeneratedRegex(@"(.+)\.(.+)-meta\.xml", RegexOptions.CultureInvariant)]
    private static partial Regex MetadataXmlRegex();

    [GeneratedRegex(@"(.+)-meta\.xml$", RegexOptions.CultureInvariant)]
    private static partial Regex FolderMetadataXmlRegex();

    /// <summary>
    /// Gets the file or directory name with everything from the first '.' onward stripped.
    /// </summary>
    public static string BaseName(string fsPath)
    {
        string fileName = GetFileName(fsPath);
        int dotIndex = fileName.IndexOf('.');
        return dotIndex >= 0 ? fileName[..dotIndex] : fileName;
    }

    /// <summary>
    /// Gets the file name without <c>-meta.xml</c> or the type's suffix/legacySuffix, preserving dots inside the name.
    /// </summary>
    public static string BaseWithoutSuffixes(string fsPath, MetadataType metadataType)
    {
        string fileName = GetFileName(fsPath);
        int metaIndex = fileName.IndexOf(MetaXmlSuffix, StringComparison.Ordinal);
        if (metaIndex >= 0)
        {
            fileName = fileName.Remove(metaIndex, MetaXmlSuffix.Length);
        }

        string[] parts = fileName.Split('.');
        var kept = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (part == metadataType.Suffix)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(metadataType.LegacySuffix) && part == metadataType.LegacySuffix)
            {
                continue;
            }

            kept.Add(part);
        }

        return string.Join('.', kept);
    }

    /// <summary>
    /// Gets the extension name without the leading '.' (or empty string if none).
    /// </summary>
    public static string ExtName(string fsPath)
    {
        string fileName = GetFileName(fsPath);
        int lastDot = fileName.LastIndexOf('.');
        return lastDot > 0 && lastDot < fileName.Length - 1
            ? fileName[(lastDot + 1)..]
            : string.Empty;
    }

    /// <summary>
    /// Gets the parent directory name of <paramref name="fsPath"/>.
    /// </summary>
    public static string ParentName(string fsPath)
    {
        string? dir = Path.GetDirectoryName(fsPath);
        return string.IsNullOrEmpty(dir) ? string.Empty : Path.GetFileName(dir);
    }

    /// <summary>
    /// Splits a path into segments on the platform directory separator (preserving empty leading segment for absolute paths).
    /// </summary>
    public static string[] SplitSegments(string fsPath) =>
        fsPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// Trims a path up until and including <paramref name="part"/>. Returns <paramref name="fsPath"/> if not found.
    /// </summary>
    public static string TrimUntil(string fsPath, string part, bool untilLast = false)
    {
        string[] parts = SplitSegments(fsPath);
        int index = untilLast
            ? Array.LastIndexOf(parts, part)
            : Array.IndexOf(parts, part);

        if (index < 0)
        {
            return fsPath;
        }

        return string.Join(Path.DirectorySeparatorChar, parts[index..]);
    }

    /// <summary>
    /// Parses a <c>&lt;fullName&gt;.&lt;suffix&gt;-meta.xml</c> file path. Returns <see langword="null"/> if it does not match.
    /// </summary>
    public static MetadataXmlInfo? ParseMetadataXml(string fsPath)
    {
        string fileName = GetFileName(fsPath);
        Match match = MetadataXmlRegex().Match(fileName);
        if (!match.Success)
        {
            return null;
        }

        return new MetadataXmlInfo(
            match.Groups[1].Value,
            match.Groups[2].Value,
            fsPath);
    }

    /// <summary>
    /// Parses a folder metadata XML file (<c>&lt;folder&gt;-meta.xml</c> without dots in the folder name).
    /// </summary>
    internal static MetadataXmlInfo? ParseFolderMetadataXmlStrict(string fsPath)
    {
        string fileName = GetFileName(fsPath);
        Match match = FolderMetadataXmlRegex().Match(fileName);
        if (!match.Success || match.Groups[1].Value.Contains('.', StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = SplitSegments(fsPath);
        return parts.Length > 1
            ? new MetadataXmlInfo(match.Groups[1].Value, null, fsPath)
            : null;
    }

    /// <summary>
    /// Returns the '/'-joined fullName for a nested metadata file under <paramref name="directoryName"/>.
    /// </summary>
    public static string? ParseNestedFullName(string fsPath, string directoryName)
    {
        string[] parts = SplitSegments(fsPath);
        int typeDirIndex = Array.LastIndexOf(parts, directoryName);
        if (typeDirIndex < 0)
        {
            return null;
        }

        string[] prefix = parts[(typeDirIndex + 1)..];
        if (prefix.Length == 0)
        {
            return null;
        }

        string last = prefix[^1].Replace(MetaXmlSuffix, string.Empty, StringComparison.Ordinal);
        int dotIndex = last.IndexOf('.');
        prefix[^1] = dotIndex >= 0 ? last[..dotIndex] : last;
        return string.Join('/', prefix);
    }

    /// <summary>
    /// Calculates the package-relative path for a component file in Source or Metadata format.
    /// </summary>
    public static string CalculateRelativePath(
        MetadataFormat format,
        MetadataType self,
        MetadataType? parentType,
        string fullName,
        string fsPath)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(fullName);
        ArgumentNullException.ThrowIfNull(fsPath);

        EnsureSafeDirectoryName(self.DirectoryName, self.Name);
        if (parentType is not null)
        {
            EnsureSafeDirectoryName(parentType.DirectoryName, parentType.Name);
        }

        string basePrefix = format == MetadataFormat.Source ? DefaultPackageRootSfdx : string.Empty;
        bool keepFolderTree =
            string.IsNullOrEmpty(self.Suffix)
            || self.InFolder == true
            || !string.IsNullOrEmpty(self.FolderContentType)
            || self.Id is "digitalexperiencebundle" or "digitalexperience" or "uibundle";

        if (keepFolderTree)
        {
            string trimmed = TrimUntil(fsPath, self.DirectoryName, untilLast: true);
            return string.IsNullOrEmpty(basePrefix) ? trimmed : Path.Combine(basePrefix, trimmed);
        }

        if (!string.IsNullOrEmpty(self.FolderType))
        {
            if (!string.IsNullOrEmpty(parentType?.FolderType) && parentType.FolderType != self.Id)
            {
                string trimmed = TrimUntil(fsPath, parentType.DirectoryName);
                return string.IsNullOrEmpty(basePrefix) ? trimmed : Path.Combine(basePrefix, trimmed);
            }

            string topFolder = fullName.Split('/')[0];
            return string.IsNullOrEmpty(basePrefix)
                ? Path.Combine(self.DirectoryName, topFolder, GetFileName(fsPath))
                : Path.Combine(basePrefix, self.DirectoryName, topFolder, GetFileName(fsPath));
        }

        return string.IsNullOrEmpty(basePrefix)
            ? Path.Combine(self.DirectoryName, GetFileName(fsPath))
            : Path.Combine(basePrefix, self.DirectoryName, GetFileName(fsPath));
    }

    internal static string GetFileName(string fsPath)
    {
        string trimmed = fsPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        int sep = trimmed.LastIndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        return sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
    }

    internal static string NormalizeToPosix(string path) =>
        path.Replace('\\', '/');

    internal static bool PathsEqual(string? left, string? right) =>
        left is null || right is null
            ? left is null && right is null
            : string.Equals(NormalizeToPosix(left), NormalizeToPosix(right), StringComparison.Ordinal);

    private static void EnsureSafeDirectoryName(string directoryName, string typeName)
    {
        string[] segments = directoryName.Split('/', '\\');
        if (segments.Any(s => s == ".."))
        {
            throw new InvalidOperationException(
                $"The directoryName '{directoryName}' for metadata type '{typeName}' contains path segments that resolve outside the project root.");
        }
    }
}
