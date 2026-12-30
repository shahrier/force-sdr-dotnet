using System.Xml;
using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;

namespace ForceSdr.Resolve;

/// <summary>
/// Representation of a Salesforce metadata component in a file tree.
/// Mirrors <c>SourceComponent</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class SourceComponent : IMetadataComponent
{
    public SourceComponent(
        string name,
        MetadataType type,
        ITreeContainer? tree = null,
        ForceIgnore? forceIgnore = null,
        string? xml = null,
        string? content = null,
        SourceComponent? parent = null,
        MetadataType? parentType = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);

        Name = name;
        Type = type;
        Xml = xml;
        Content = content;
        Parent = parent;
        ParentType = parentType;
        Tree = tree ?? new FileSystemTreeContainer();
        ForceIgnore = forceIgnore ?? ForceIgnore.Empty;
    }

    public string Name { get; }

    public MetadataType Type { get; }

    public string? Xml { get; }

    public string? Content { get; internal set; }

    public SourceComponent? Parent { get; }

    public MetadataType? ParentType { get; }

    public ITreeContainer Tree { get; }

    public ForceIgnore ForceIgnore { get; }

    /// <summary>
    /// Gets the component's canonical full name (including parent prefix when applicable).
    /// </summary>
    public string FullName
    {
        get
        {
            if (Type.IgnoreParsedFullName == true)
            {
                return Type.Name;
            }

            if (Parent is not null && Type.IgnoreParentName == true)
            {
                if (string.IsNullOrEmpty(Name))
                {
                    throw new InvalidOperationException(
                        $"Component was initialized without a name: {Xml ?? "<no xml>"} ({Type.Name})");
                }

                return Name;
            }

            return Parent is not null ? $"{Parent.FullName}.{Name}" : Name;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> unless the metadata type explicitly sets <c>isAddressable: false</c>.
    /// </summary>
    public bool IsAddressable => Type.IsAddressable != false;

    /// <summary>
    /// Returns whether this component is marked for destructive deletion.
    /// </summary>
    public bool IsMarkedForDelete { get; private set; }

    /// <summary>
    /// Gets the destructive changes phase for this component when marked for deletion.
    /// </summary>
    public DestructiveChangesType? DestructiveChangesType { get; private set; }

    /// <summary>
    /// Marks this component for pre- or post-deploy destructive deletion.
    /// </summary>
    public void SetMarkedForDelete(DestructiveChangesType? destructiveChangesType)
    {
        if (destructiveChangesType is null)
        {
            IsMarkedForDelete = false;
            DestructiveChangesType = null;
        }
        else
        {
            IsMarkedForDelete = true;
            DestructiveChangesType = destructiveChangesType;
        }
    }

    /// <summary>
    /// Recursively yields all non-ignored content files under <see cref="Content"/>, excluding <see cref="Xml"/>.
    /// </summary>
    public IReadOnlyList<string> WalkContent()
    {
        var results = new List<string>();
        if (string.IsNullOrEmpty(Content))
        {
            return results;
        }

        foreach (string path in Walk(Content))
        {
            if (!string.Equals(path, Xml, StringComparison.Ordinal))
            {
                results.Add(path);
            }
        }

        return results;
    }

    /// <summary>
    /// Returns the valid child components of a parent component (both decomposed and non-decomposed).
    /// </summary>
    public IReadOnlyList<SourceComponent> GetChildren()
    {
        if (Parent is not null || Type.Children is null)
        {
            return [];
        }

        IReadOnlyList<SourceComponent> children = !string.IsNullOrEmpty(Content)
            ? GetDecomposedChildren(Content)
            : GetNonDecomposedChildren();

        foreach (SourceComponent child in children)
        {
            if (!Type.Children.Types.ContainsKey(child.Type.Id))
            {
                throw new TypeInferenceException(
                    child.Xml ?? child.Content ?? string.Empty,
                    $"Unexpected child metadata [{child.Xml ?? child.Content}] found for parent type [{Type.Name}]");
            }
        }

        return children;
    }

    /// <summary>
    /// Calculates the package-relative path for <paramref name="fsPath"/> in Source or Metadata format.
    /// </summary>
    public string GetPackageRelativePath(string fsPath, MetadataFormat format) =>
        MetadataPath.CalculateRelativePath(format, Type, ParentType, FullName, fsPath);

    private List<SourceComponent> GetDecomposedChildren(string dirPath)
    {
        var children = new List<SourceComponent>();
        MetadataTypeChildren childDefs = Type.Children!;

        foreach (string fsPath in Walk(dirPath))
        {
            MetadataXmlInfo? childXml = MetadataPath.ParseMetadataXml(fsPath);
            if (childXml?.Suffix is null)
            {
                continue;
            }

            bool isRootXml = childXml.Suffix == Type.Suffix
                || (!string.IsNullOrEmpty(Type.LegacySuffix) && childXml.Suffix == Type.LegacySuffix);
            if (isRootXml)
            {
                continue;
            }

            if (!childDefs.Suffixes.TryGetValue(childXml.Suffix, out string? childTypeId)
                || !childDefs.Types.TryGetValue(childTypeId, out MetadataType? childType))
            {
                throw new TypeInferenceException(
                    fsPath,
                    $"Unexpected child metadata [{fsPath}] found for parent type [{Type.Name}]");
            }

            string childName = !string.IsNullOrEmpty(childType.Suffix)
                ? MetadataPath.BaseWithoutSuffixes(fsPath, childType)
                : MetadataPath.BaseName(fsPath);

            children.Add(new SourceComponent(
                name: childName,
                type: childType,
                tree: Tree,
                forceIgnore: ForceIgnore,
                xml: fsPath,
                parent: this));
        }

        return children;
    }

    private List<SourceComponent> GetNonDecomposedChildren()
    {
        if (string.IsNullOrEmpty(Xml))
        {
            return [];
        }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        using Stream stream = Tree.OpenRead(Xml);
        using XmlReader reader = XmlReader.Create(stream, settings);
        XDocument doc = XDocument.Load(reader);
        XElement? root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, Type.Name, StringComparison.Ordinal))
        {
            return [];
        }

        var children = new List<SourceComponent>();
        foreach (MetadataType childType in Type.Children!.Types.Values)
        {
            if (string.IsNullOrEmpty(childType.UniqueIdElement) || string.IsNullOrEmpty(childType.XmlElementName))
            {
                continue;
            }

            foreach (XElement element in root.Elements())
            {
                if (!string.Equals(element.Name.LocalName, childType.XmlElementName, StringComparison.Ordinal))
                {
                    continue;
                }

                XElement? idElement = element.Elements()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, childType.UniqueIdElement, StringComparison.Ordinal));
                string? name = idElement?.Value.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    throw new InvalidOperationException(
                        $"Missing {childType.UniqueIdElement} on {childType.Name} in {Xml}");
                }

                children.Add(new SourceComponent(
                    name: name,
                    type: childType,
                    tree: Tree,
                    forceIgnore: ForceIgnore,
                    xml: Xml,
                    parent: this));
            }
        }

        return children;
    }

    private IEnumerable<string> Walk(string fsPath)
    {
        if (!Tree.IsDirectory(fsPath))
        {
            yield return fsPath;
            yield break;
        }

        foreach (string child in Tree.ReadDirectory(fsPath))
        {
            string childPath = Path.Combine(fsPath, child);
            bool isDir = Tree.IsDirectory(childPath);
            if (ForceIgnore.Denies(childPath, isDir))
            {
                continue;
            }

            if (isDir)
            {
                foreach (string nested in Walk(childPath))
                {
                    yield return nested;
                }
            }
            else
            {
                yield return childPath;
            }
        }
    }
}
