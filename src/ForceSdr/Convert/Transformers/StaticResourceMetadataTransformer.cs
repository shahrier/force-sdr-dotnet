using System.IO.Compression;
using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Metadata transformer for <c>StaticResource</c> components (handles single files and expanded archive folders).
/// </summary>
public sealed class StaticResourceMetadataTransformer(RegistryAccess registry, ConvertContext context)
    : IMetadataTransformer
{
    private const string DefaultContentType = "application/octet-stream";

    private static readonly HashSet<string> ArchiveMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/zip",
        "application/x-zip-compressed",
        "application/jar"
    };

    private static readonly Dictionary<string, string> MimeToExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/octet-stream"] = "bin",
        ["application/javascript"] = "js",
        ["application/x-javascript"] = "js",
        ["text/javascript"] = "js",
        ["application/json"] = "json",
        ["application/pdf"] = "pdf",
        ["application/xml"] = "xml",
        ["text/xml"] = "xml",
        ["text/css"] = "css",
        ["text/csv"] = "csv",
        ["text/html"] = "html",
        ["text/plain"] = "txt",
        ["text/x-haml"] = "haml",
        ["image/png"] = "png",
        ["image/x-png"] = "png",
        ["image/jpeg"] = "jpg",
        ["image/gif"] = "gif",
        ["image/svg+xml"] = "svg",
        ["image/webp"] = "webp",
        ["image/x-icon"] = "ico",
        ["font/woff"] = "woff",
        ["font/woff2"] = "woff2",
        ["font/ttf"] = "ttf",
        ["font/otf"] = "otf",
        ["application/font-woff"] = "woff",
        ["application/font-woff2"] = "woff2",
        ["application/x-font-ttf"] = "ttf",
        ["audio/mpeg"] = "mp3",
        ["audio/wav"] = "wav",
        ["video/mp4"] = "mp4"
    };

    public RegistryAccess Registry { get; } = registry;

    public ConvertContext Context { get; } = context;

    public IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component)
    {
        if (string.IsNullOrEmpty(component.Content))
        {
            throw new ConversionException(
                $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) is missing its content file.");
        }

        if (string.IsNullOrEmpty(component.Xml))
        {
            throw new ConversionException(
                $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) does not have an associated metadata xml to parse");
        }

        string contentPath = component.Content;
        string xmlPath = component.Xml;
        string baseName = MetadataPath.BaseName(contentPath);
        string resourceOutput = Path.Combine(component.Type.DirectoryName, $"{baseName}.{component.Type.Suffix ?? string.Empty}");
        string xmlOutput = Path.Combine(component.Type.DirectoryName, MetadataPath.GetFileName(xmlPath));

        WriteInfo contentWrite;
        if (component.Tree.IsDirectory(contentPath))
        {
            string contentType = GetContentType(component);
            if (!ArchiveMimeTypes.Contains(contentType))
            {
                throw new ConversionException(
                    $"A StaticResource directory must have a content type of application/zip or application/jar - found {contentType} for {component.Name}.");
            }

            List<string> files = component.WalkContent()
                .OrderBy(p => MetadataPath.NormalizeToPosix(Path.GetRelativePath(contentPath, p)), StringComparer.Ordinal)
                .ToList();
            if (files.Count == 0)
            {
                throw new ConversionException(
                    $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) is missing its content file.");
            }

            byte[] zipBytes = BuildZipBuffer(component.Tree, contentPath, files);
            contentWrite = WriteInfo.FromBytes(resourceOutput, zipBytes);
        }
        else
        {
            contentWrite = new WriteInfo(resourceOutput, () => component.Tree.OpenRead(contentPath));
        }

        var xmlWrite = new WriteInfo(xmlOutput, () => component.Tree.OpenRead(xmlPath));
        return [contentWrite, xmlWrite];
    }

    public IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component) =>
        ToSourceFormat(component, mergeWith: null, mergeSet: null);

    public IReadOnlyList<WriteInfo> ToSourceFormat(
        SourceComponent component,
        SourceComponent? mergeWith,
        ComponentSet? mergeSet)
    {
        if (string.IsNullOrEmpty(component.Content))
        {
            return [];
        }

        if (string.IsNullOrEmpty(component.Xml))
        {
            throw new ConversionException(
                $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) does not have an associated metadata xml to parse");
        }

        string contentType = GetContentType(component);
        string baseContentPath;
        if (!string.IsNullOrEmpty(mergeWith?.Content))
        {
            baseContentPath = mergeWith.Tree.IsDirectory(mergeWith.Content)
                ? mergeWith.Content
                : Path.Combine(
                    Path.GetDirectoryName(mergeWith.Content) ?? string.Empty,
                    MetadataPath.BaseName(mergeWith.Content));
        }
        else
        {
            string baseContentRel = component.GetPackageRelativePath(component.Content, MetadataFormat.Source);
            baseContentPath = Path.Combine(
                Path.GetDirectoryName(baseContentRel) ?? string.Empty,
                MetadataPath.BaseName(baseContentRel));
        }

        string xmlOutput = !string.IsNullOrEmpty(mergeWith?.Xml)
            ? mergeWith.Xml
            : component.GetPackageRelativePath(MetadataPath.GetFileName(component.Xml), MetadataFormat.Source);

        bool shouldUnzip = ArchiveMimeTypes.Contains(contentType)
            && (mergeWith is null
                || (!string.IsNullOrEmpty(mergeWith.Content) && mergeWith.Tree.IsDirectory(mergeWith.Content)));

        var writes = new List<WriteInfo>();
        if (shouldUnzip)
        {
            byte[] archiveBytes = component.Tree.ReadFile(component.Content);
            using var ms = new MemoryStream(archiveBytes, writable: false);
            ZipArchive archive;
            try
            {
                archive = new ZipArchive(ms, ZipArchiveMode.Read);
            }
            catch (InvalidDataException ex)
            {
                throw new ConversionException(
                    $"Unable to open zip file {component.Content} for {component.Name} ({component.Xml})",
                    ex);
            }

            using (archive)
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string rawName = entry.FullName.Replace('\\', '/');
                    if (rawName.EndsWith('/'))
                    {
                        continue;
                    }

                    ValidateNoZipSlip(rawName, component.Name);

                    string destRel = Path.Combine(
                        baseContentPath,
                        rawName.Replace('/', Path.DirectorySeparatorChar));

                    byte[] entryBytes;
                    using (Stream entryStream = entry.Open())
                    using (var entryMs = new MemoryStream())
                    {
                        entryStream.CopyTo(entryMs);
                        entryBytes = entryMs.ToArray();
                    }

                    writes.Add(WriteInfo.FromBytes(destRel, entryBytes));
                }
            }
        }
        else
        {
            string contentDest = !string.IsNullOrEmpty(mergeWith?.Content) && !mergeWith.Tree.IsDirectory(mergeWith.Content)
                ? mergeWith.Content
                : $"{baseContentPath}.{GetExtensionFromContentType(contentType)}";
            string contentPath = component.Content;
            writes.Add(new WriteInfo(contentDest, () => component.Tree.OpenRead(contentPath)));
        }

        string xmlPath = component.Xml;
        writes.Add(new WriteInfo(xmlOutput, () => component.Tree.OpenRead(xmlPath)));
        return writes;
    }

    private static byte[] BuildZipBuffer(ITreeContainer tree, string rootDir, IReadOnlyList<string> files)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string file in files)
            {
                string entryName = MetadataPath.NormalizeToPosix(Path.GetRelativePath(rootDir, file));
                ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.SmallestSize);
                using Stream entryStream = entry.Open();
                using Stream sourceStream = tree.OpenRead(file);
                sourceStream.CopyTo(entryStream);
            }
        }

        return ms.ToArray();
    }

    private static string GetContentType(SourceComponent component)
    {
        using Stream stream = component.Tree.OpenRead(component.Xml!);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        XElement? root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "StaticResource", StringComparison.Ordinal))
        {
            throw new ConversionException(
                $"A StaticResource must have an associated .resource file, missing staticresources/{component.Name}.resource-meta.xml");
        }

        string? contentType = MetadataXmlSerializer.GetDirectChildValue(root, "contentType");
        if (contentType is null)
        {
            throw new ConversionException(
                $"A StaticResource must have an associated .resource file, missing staticresources/{component.Name}.resource-meta.xml");
        }

        return string.IsNullOrEmpty(contentType) ? DefaultContentType : contentType.Trim();
    }

    private static string GetExtensionFromContentType(string contentType)
    {
        string normalized = contentType.Split(';', 2)[0].Trim();
        return MimeToExtension.TryGetValue(normalized, out string? ext) ? ext : "bin";
    }

    private static void ValidateNoZipSlip(string entryName, string componentName)
    {
        if (entryName.Contains('\0', StringComparison.Ordinal)
            || entryName.StartsWith('/')
            || entryName.Contains(':', StringComparison.Ordinal))
        {
            throw new ConversionException(
                $"Entry '{entryName}' in static resource '{componentName}' resolves to a location outside the extraction directory.");
        }

        string[] segments = entryName.Split('/');
        if (segments.Any(s => s == ".."))
        {
            throw new ConversionException(
                $"Entry '{entryName}' in static resource '{componentName}' resolves to a location outside the extraction directory.");
        }
    }
}
