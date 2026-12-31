using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Metadata transformer for non-decomposed container types (for example, <c>CustomLabels</c> -> <c>CustomLabel</c>).
/// Source -> Metadata uses <see cref="DecomposedMetadataTransformer"/> recomposition (<c>startEmpty</c>).
/// </summary>
public sealed class NonDecomposedMetadataTransformer(RegistryAccess registry, ConvertContext context)
    : DecomposedMetadataTransformer(registry, context)
{
    public override IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component)
    {
        if (string.IsNullOrEmpty(component.Xml))
        {
            return [];
        }

        if (component.Type.Children is null || component.Type.Children.Types.Count == 0)
        {
            throw new ConversionException(
                $"No child types found in registry for {component.Type.Name} (reading {component.FullName} at {component.Xml})");
        }

        MetadataType childType = component.Type.Children.Types.Values.First();
        if (string.IsNullOrEmpty(childType.UniqueIdElement))
        {
            throw new ConversionException(
                $"No uniqueIdElement found in registry for {component.Type.Name} (reading {component.FullName} at {component.Xml}).");
        }

        XDocument doc;
        using (Stream stream = component.Tree.OpenRead(component.Xml))
        {
            doc = MetadataXmlSerializer.LoadDocument(stream);
        }

        XElement? root = doc.Root;
        if (root is null)
        {
            return [];
        }

        string elementName = component.Type.DirectoryName;
        Context.NonDecomposition.ExampleComponent ??= component;

        foreach (XElement child in root.Elements())
        {
            if (!string.Equals(child.Name.LocalName, elementName, StringComparison.Ordinal))
            {
                continue;
            }

            string? childName = MetadataXmlSerializer.GetDirectChildValue(child, childType.UniqueIdElement);
            if (string.IsNullOrEmpty(childName))
            {
                throw new ConversionException(
                    $"The uniqueIdElement {childType.UniqueIdElement} was not found on the child (reading {component.FullName} at {component.Xml}).");
            }

            Context.NonDecomposition.ChildrenByUniqueElement[childName] =
                MetadataXmlSerializer.NormalizeElement(child, isRoot: false);
        }

        return [];
    }

    public override IReadOnlyList<WriteInfo> ToSourceFormat(
        SourceComponent component,
        SourceComponent? mergeWith,
        ComponentSet? mergeSet) =>
        ToSourceFormat(component);

    internal static IReadOnlyList<WriteInfo> FinalizeNonDecomposition(
        ConvertContext context,
        ComponentSet? mergeWith = null,
        string? defaultDirectory = null)
    {
        NonDecompositionState state = context.NonDecomposition;
        if (state.ChildrenByUniqueElement.Count == 0 || state.ExampleComponent is null)
        {
            return [];
        }

        SourceComponent example = state.ExampleComponent;
        string elementName = MetadataXmlSerializer.GetXmlElementName(example.Type);

        if (mergeWith is null)
        {
            XElement root = BuildContainerRoot(example.Type.Name, elementName, state.ChildrenByUniqueElement.Values);
            return [WriteInfo.FromUtf8(GetRelativeOutputPath(example), MetadataXmlSerializer.FormatDocument(root))];
        }

        if (example.Type.Children is null || example.Type.Children.Types.Count == 0)
        {
            throw new ConversionException(
                $"No child types found in registry for {example.Type.Name} (reading {example.FullName} at {example.Xml})");
        }

        MetadataType childType = example.Type.Children.Types.Values.First();
        string uniqueIdElement = childType.UniqueIdElement ?? "fullName";

        // Build per-file ordered child maps from local matching non-decomposed container files.
        var mergeMap = new OrderedDictionary<string, OrderedDictionary<string, XElement>>(StringComparer.Ordinal);
        var childOwnerMap = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (SourceComponent local in mergeWith.GetSourceComponents())
        {
            if (!string.Equals(local.Type.Name, example.Type.Name, StringComparison.Ordinal)
                || string.IsNullOrEmpty(local.Xml))
            {
                continue;
            }

            string localPath = Path.GetFullPath(local.Xml);
            if (mergeMap.ContainsKey(localPath))
            {
                continue;
            }

            OrderedDictionary<string, XElement> children = LoadExistingChildren(local.Tree, localPath, elementName, uniqueIdElement);
            mergeMap[localPath] = children;
            foreach (string childName in children.Keys)
            {
                childOwnerMap.TryAdd(childName, localPath);
            }
        }

        string defaultRel = GetRelativeOutputPath(example);
        string defaultKey = !string.IsNullOrEmpty(defaultDirectory)
            ? Path.GetFullPath(Path.Combine(defaultDirectory, defaultRel))
            : defaultRel;

        if (!mergeMap.ContainsKey(defaultKey))
        {
            mergeMap[defaultKey] = File.Exists(defaultKey)
                ? LoadExistingChildren(new FileSystemTreeContainer(), defaultKey, elementName, uniqueIdElement)
                : new OrderedDictionary<string, XElement>(StringComparer.Ordinal);
            foreach (string childName in mergeMap[defaultKey].Keys)
            {
                childOwnerMap.TryAdd(childName, defaultKey);
            }
        }

        var filesToWrite = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string childName, XElement incomingChild) in state.ChildrenByUniqueElement)
        {
            string targetFile = childOwnerMap.TryGetValue(childName, out string? owner) ? owner : defaultKey;
            mergeMap[targetFile][childName] = incomingChild;
            filesToWrite.Add(targetFile);
        }

        var writes = new List<WriteInfo>(filesToWrite.Count);
        foreach ((string filePath, OrderedDictionary<string, XElement> children) in mergeMap)
        {
            if (!filesToWrite.Contains(filePath))
            {
                continue;
            }

            XElement root = BuildContainerRoot(example.Type.Name, elementName, children.Values);
            writes.Add(WriteInfo.FromUtf8(filePath, MetadataXmlSerializer.FormatDocument(root)));
        }

        return writes;
    }

    private static OrderedDictionary<string, XElement> LoadExistingChildren(
        ITreeContainer tree,
        string xmlPath,
        string elementName,
        string uniqueIdElement)
    {
        var children = new OrderedDictionary<string, XElement>(StringComparer.Ordinal);
        if (!tree.Exists(xmlPath))
        {
            return children;
        }

        using Stream stream = tree.OpenRead(xmlPath);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        if (doc.Root is null)
        {
            return children;
        }

        foreach (XElement child in doc.Root.Elements())
        {
            if (!string.Equals(child.Name.LocalName, elementName, StringComparison.Ordinal))
            {
                continue;
            }

            string? name = MetadataXmlSerializer.GetDirectChildValue(child, uniqueIdElement);
            if (!string.IsNullOrEmpty(name))
            {
                children[name] = MetadataXmlSerializer.NormalizeElement(child, isRoot: false);
            }
        }

        return children;
    }

    private static XElement BuildContainerRoot(string rootName, string elementName, IEnumerable<XElement> items) =>
        MetadataXmlSerializer.CreateMetadataRoot(
            rootName,
            items.Select(el =>
            {
                XElement clone = MetadataXmlSerializer.NormalizeElement(el, isRoot: false);
                if (!string.Equals(clone.Name.LocalName, elementName, StringComparison.Ordinal))
                {
                    clone.Name = el.Name.Namespace + elementName;
                }

                return clone;
            }));

    private static string GetRelativeOutputPath(SourceComponent example)
    {
        string baseName = example.FullName.Split('.')[0];
        string relDir = MetadataPath.CalculateRelativePath(
            MetadataFormat.Source,
            example.Type,
            parentType: null,
            example.FullName,
            string.Empty);
        return Path.Combine(
            relDir,
            $"{baseName}.{example.Type.Suffix ?? string.Empty}{MetadataPath.MetaXmlSuffix}");
    }
}
