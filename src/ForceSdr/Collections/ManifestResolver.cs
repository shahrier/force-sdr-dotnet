using System.Text;
using System.Xml;
using System.Xml.Linq;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Collections;

/// <summary>
/// Parsed manifest metadata and resolved <see cref="MetadataComponent"/> entries.
/// </summary>
public sealed record ResolvedManifest(
    IReadOnlyList<MetadataComponent> Components,
    string? ApiVersion,
    string? FullName);

/// <summary>
/// Parses Salesforce manifest XML files (<c>package.xml</c> / <c>destructiveChanges*.xml</c>) into metadata components.
/// Mirrors <c>ManifestResolver</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class ManifestResolver
{
    private readonly ITreeContainer _tree;
    private readonly RegistryAccess _registry;

    public ManifestResolver(ITreeContainer? tree = null, RegistryAccess? registry = null)
    {
        _tree = tree ?? new FileSystemTreeContainer();
        _registry = registry ?? new RegistryAccess();
    }

    public ResolvedManifest Resolve(string manifestPath)
    {
        ArgumentNullException.ThrowIfNull(manifestPath);

        byte[] bytes = _tree.ReadFile(manifestPath);
        string contents = Encoding.UTF8.GetString(bytes);
        return Parse(contents, manifestPath);
    }

    public async Task<ResolvedManifest> ResolveAsync(
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifestPath);

        byte[] bytes = await _tree.ReadFileAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        string contents = Encoding.UTF8.GetString(bytes);
        return Parse(contents, manifestPath);
    }

    public ResolvedManifest Parse(string xmlContent, string sourceName = "<memory>")
    {
        ArgumentNullException.ThrowIfNull(xmlContent);

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var stringReader = new StringReader(xmlContent);
            using XmlReader reader = XmlReader.Create(stringReader, settings);
            doc = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            throw new InvalidManifestException(
                $"Invalid manifest file: {sourceName}. {ex.Message} (Line {ex.LineNumber} Column {ex.LinePosition})",
                ex);
        }

        XElement? packageElement = doc.Root;
        if (packageElement is null || !string.Equals(packageElement.Name.LocalName, "Package", StringComparison.Ordinal))
        {
            throw new InvalidManifestException(
                $"Invalid manifest file: {sourceName}. Expected root <Package> element.");
        }

        string? apiVersion = packageElement.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, "version", StringComparison.Ordinal))
            ?.Value.Trim();

        string? fullName = packageElement.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, "fullName", StringComparison.Ordinal))
            ?.Value.Trim();

        var components = new List<MetadataComponent>();
        foreach (XElement typesElement in packageElement.Elements()
            .Where(e => string.Equals(e.Name.LocalName, "types", StringComparison.Ordinal)))
        {
            string? typeName = typesElement.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "name", StringComparison.Ordinal))
                ?.Value.Trim();

            if (string.IsNullOrEmpty(typeName))
            {
                throw new InvalidManifestException(
                    $"Invalid types definition in manifest file: {sourceName}\nFound: \"{typeName ?? string.Empty}\"");
            }

            MetadataType type = _registry.GetTypeByName(typeName);
            MetadataType? parentType = !string.IsNullOrEmpty(type.FolderType)
                ? _registry.GetTypeByName(type.FolderType)
                : null;

            List<string> members = typesElement.Elements()
                .Where(e => string.Equals(e.Name.LocalName, "members", StringComparison.Ordinal))
                .Select(e => e.Value)
                .ToList();

            foreach (string rawMember in members)
            {
                string resolvedName = ResolveFullName(rawMember, parentType);
                MetadataType resolvedType = parentType is null
                    ? type
                    : ResolveType(rawMember, type, members, parentType);

                components.Add(new MetadataComponent(resolvedName, resolvedType));
            }
        }

        return new ResolvedManifest(components, string.IsNullOrEmpty(apiVersion) ? null : apiVersion, string.IsNullOrEmpty(fullName) ? null : fullName);
    }

    private static string ResolveFullName(string fullName, MetadataType? parentType) =>
        !string.IsNullOrEmpty(parentType?.FolderContentType) && fullName.EndsWith('/')
            ? fullName[..^1]
            : fullName;

    private static MetadataType ResolveType(
        string fullName,
        MetadataType type,
        IReadOnlyList<string> members,
        MetadataType parentType)
    {
        if (string.IsNullOrEmpty(type.FolderType))
        {
            return type;
        }

        if (!string.IsNullOrEmpty(parentType.FolderContentType) && fullName.EndsWith('/'))
        {
            return parentType;
        }

        return IsMemberNestedInFolder(fullName, type, parentType, members) ? parentType : type;
    }

    private static bool IsMemberNestedInFolder(
        string fullName,
        MetadataType type,
        MetadataType parentType,
        IReadOnlyList<string> members)
    {
        if (type.InFolder == true)
        {
            if (!fullName.Contains('/', StringComparison.Ordinal))
            {
                return true;
            }

            string prefix = $"{fullName}/";
            foreach (string member in members)
            {
                if (member.Contains(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        return !string.Equals(parentType.FolderType, parentType.Id, StringComparison.Ordinal);
    }
}
