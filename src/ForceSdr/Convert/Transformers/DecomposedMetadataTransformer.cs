using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Metadata transformer for decomposed types (<c>CustomObject</c>, <c>CustomObjectTranslation</c>, etc.).
/// Recomposition is finalized once all components have passed through <see cref="MetadataConverter"/>.
/// </summary>
public class DecomposedMetadataTransformer(RegistryAccess registry, ConvertContext context)
    : IMetadataTransformer
{
    private static readonly XNamespace MetadataNs = PackageManifest.MetadataNamespace;

    protected RegistryAccess Registry { get; } = registry;

    protected ConvertContext Context { get; } = context;

    public virtual IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component)
    {
        if (component.Parent is { } parent)
        {
            string key = ComponentSet.SimpleKey(parent);
            if (!Context.Recomposition.TryGetValue(key, out RecompositionEntry? entry))
            {
                entry = new RecompositionEntry(parent);
                Context.Recomposition[key] = entry;
            }

            entry.Children.Add(component);
        }
        else
        {
            string key = ComponentSet.SimpleKey(component);
            if (!Context.Recomposition.TryGetValue(key, out RecompositionEntry? entry))
            {
                entry = new RecompositionEntry(component);
                Context.Recomposition[key] = entry;
            }
            else if (!string.IsNullOrEmpty(component.Xml) && string.IsNullOrEmpty(entry.Parent.Xml))
            {
                entry.Parent = component;
            }

            foreach (SourceComponent child in component.GetChildren())
            {
                entry.Children.Add(child);
            }
        }

        // Actual recomposed XML files are emitted by FinalizeRecomposition.
        return [];
    }

    public virtual IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component) =>
        ToSourceFormat(component, mergeWith: null, mergeSet: null);

    public virtual IReadOnlyList<WriteInfo> ToSourceFormat(
        SourceComponent component,
        SourceComponent? mergeWith,
        ComponentSet? mergeSet)
    {
        string parentOutput = !string.IsNullOrEmpty(mergeWith?.Xml)
            ? mergeWith.Xml
            : GetDefaultSourceOutput(component);
        if (component.ForceIgnore.Denies(parentOutput))
        {
            return [];
        }

        if (string.IsNullOrEmpty(component.Xml))
        {
            return [];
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

        var mergeChildren = mergeWith is null
            ? null
            : new ComponentSet(mergeWith.GetChildren(), Registry);

        var writes = new List<WriteInfo>();
        var parentChildren = new List<XElement>();

        foreach (XElement element in root.Elements())
        {
            string? childTypeId = TagToChildTypeId(element.Name.LocalName, component.Type);
            if (childTypeId is null)
            {
                parentChildren.Add(element);
                continue;
            }

            if (component.Type.Children is null
                || !component.Type.Children.Types.TryGetValue(childTypeId, out MetadataType? childType))
            {
                throw new ConversionException(
                    $"Type {component.Type.Name} does not have a child type definition {childTypeId}.");
            }

            string? entryName = MetadataXmlSerializer.ExtractUniqueElementValue(element, childType.UniqueIdElement);
            if (string.IsNullOrEmpty(entryName))
            {
                throw new ConversionException(
                    $"Unable to extract unique identifier for child type '{childType.Name}' in '{component.Xml}'.");
            }

            string childFullName = $"{component.FullName}.{entryName}";
            string childOutput = ResolveChildMergeOutput(component, childType, childFullName, entryName, mergeWith, mergeChildren);
            if (!component.ForceIgnore.Accepts(childOutput, isDirectory: false))
            {
                continue;
            }

            XElement childRoot = MetadataXmlSerializer.CreateMetadataRoot(childType.Name, element.Elements());
            writes.Add(WriteInfo.FromUtf8(childOutput, MetadataXmlSerializer.FormatDocument(childRoot)));
        }

        bool writeParent = true;
        if (mergeWith is not null && !string.IsNullOrEmpty(mergeWith.Xml) && parentChildren.Count == 0)
        {
            using Stream localStream = mergeWith.Tree.OpenRead(mergeWith.Xml);
            XDocument localDoc = MetadataXmlSerializer.LoadDocument(localStream);
            if (localDoc.Root is not null && localDoc.Root.Elements().Any())
            {
                // Local parent XML has real values while incoming parent has none (e.g. only child fields retrieved).
                writeParent = false;
            }
        }

        if (writeParent)
        {
            XElement parentRoot = MetadataXmlSerializer.CreateMetadataRoot(component.Type.Name, parentChildren);
            writes.Add(WriteInfo.FromUtf8(parentOutput, MetadataXmlSerializer.FormatDocument(parentRoot)));
        }

        return writes;
    }

    private static string ResolveChildMergeOutput(
        SourceComponent parent,
        MetadataType childType,
        string childFullName,
        string entryName,
        SourceComponent? mergeWith,
        ComponentSet? mergeChildren)
    {
        if (mergeWith is not null && mergeChildren is not null)
        {
            var member = new MetadataMember(childFullName, childType.Name);
            SourceComponent? mergeChild = mergeChildren.GetSourceComponents(member).FirstOrDefault();
            if (mergeChild is not null && !string.IsNullOrEmpty(mergeChild.Xml))
            {
                return mergeChild.Xml;
            }

            if (childType.UnaddressableWithoutParent == true && !string.IsNullOrEmpty(mergeWith.Xml))
            {
                string parentDir = Path.GetDirectoryName(mergeWith.Xml) ?? string.Empty;
                return Path.Combine(parentDir, $"{entryName}.{childType.Suffix ?? string.Empty}{MetadataPath.MetaXmlSuffix}");
            }
        }

        return GetDefaultChildSourceOutput(parent, childType, childFullName);
    }

    internal static IReadOnlyList<WriteInfo> FinalizeRecomposition(ConvertContext context)
    {
        var writes = new List<WriteInfo>();

        foreach (RecompositionEntry entry in context.Recomposition.Values)
        {
            SourceComponent parent = entry.Parent;
            List<SourceComponent> dedupedChildren = DeduplicateChildren(entry.Children);

            var rootChildren = new List<XElement>();
            if (parent.Type.Strategies?.Recomposition != "startEmpty" && !string.IsNullOrEmpty(parent.Xml))
            {
                XElement parentRoot = LoadCachedParentRoot(context, parent);
                foreach (XElement el in parentRoot.Elements())
                {
                    rootChildren.Add(MetadataXmlSerializer.NormalizeElement(el, isRoot: false));
                }
            }

            var childEntries = new List<(string GroupName, string SortKey, XElement Element)>(dedupedChildren.Count);
            foreach (SourceComponent child in dedupedChildren)
            {
                if (child.Parent is null)
                {
                    throw new ConversionException(
                        $"Could not find parent type for {child.FullName} ({child.Type.Name})");
                }

                string groupName = MetadataXmlSerializer.GetXmlElementName(child.Type);
                XElement childElement = BuildRecomposedChildElement(context, child, groupName);
                string sortKey = MetadataXmlSerializer.ExtractUniqueElementValue(childElement, child.Type.UniqueIdElement)
                    ?? child.Name;
                childEntries.Add((groupName, sortKey, childElement));
            }

            // Group by XML element name (sorted ordinally), and sort items within each group by unique ID.
            foreach (IGrouping<string, (string GroupName, string SortKey, XElement Element)> group in childEntries
                .GroupBy(x => x.GroupName, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                foreach ((string _, string _, XElement element) in group
                    .OrderBy(x => x.SortKey, StringComparer.Ordinal))
                {
                    rootChildren.Add(element);
                }
            }

            XElement composedRoot = MetadataXmlSerializer.CreateMetadataRoot(parent.Type.Name, rootChildren);
            string outputPath = Path.Combine(
                parent.Type.DirectoryName,
                $"{parent.FullName}.{parent.Type.Suffix ?? string.Empty}");
            writes.Add(WriteInfo.FromUtf8(outputPath, MetadataXmlSerializer.FormatDocument(composedRoot)));
        }

        return writes;
    }

    private static XElement BuildRecomposedChildElement(
        ConvertContext context,
        SourceComponent child,
        string groupName)
    {
        if (child.Parent?.Type.Strategies?.Transformer == "nonDecomposed")
        {
            XElement parentRoot = LoadCachedParentRoot(context, child.Parent);
            string? uniqueId = child.Type.UniqueIdElement;

            foreach (XElement candidate in parentRoot.Elements())
            {
                if (!string.Equals(candidate.Name.LocalName, groupName, StringComparison.Ordinal))
                {
                    continue;
                }

                string? value = !string.IsNullOrEmpty(uniqueId)
                    ? MetadataXmlSerializer.GetDirectChildValue(candidate, uniqueId)
                    : null;

                if (value is not null && string.Equals(value, child.Name, StringComparison.Ordinal))
                {
                    return MetadataXmlSerializer.NormalizeElement(candidate, isRoot: false);
                }
            }

            throw new ConversionException(
                $"Invalid XML tags or unable to find matching parent xml element for {child.Type.Name} \"{child.Name}\"");
        }

        if (string.IsNullOrEmpty(child.Xml))
        {
            return new XElement(MetadataNs + groupName);
        }

        using Stream stream = child.Tree.OpenRead(child.Xml);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        XElement? root = doc.Root;
        var wrapped = new XElement(MetadataNs + groupName);
        if (root is not null)
        {
            foreach (XElement el in root.Elements())
            {
                wrapped.Add(MetadataXmlSerializer.NormalizeElement(el, isRoot: false));
            }
        }

        return wrapped;
    }

    private static XElement LoadCachedParentRoot(ConvertContext context, SourceComponent parent)
    {
        if (string.IsNullOrEmpty(parent.Xml))
        {
            return new XElement(MetadataNs + parent.Type.Name);
        }

        if (!context.ParentXmlCache.TryGetValue(parent.Xml, out XElement? cached))
        {
            using Stream stream = parent.Tree.OpenRead(parent.Xml);
            XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
            cached = doc.Root ?? new XElement(MetadataNs + parent.Type.Name);
            context.ParentXmlCache[parent.Xml] = cached;
        }

        return cached;
    }

    private static List<SourceComponent> DeduplicateChildren(List<SourceComponent> children)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SourceComponent>(children.Count);

        foreach (SourceComponent child in children)
        {
            string key = $"{child.Type.Name}#{child.FullName}";
            if (seen.Add(key))
            {
                result.Add(child);
            }
        }

        return result;
    }

    private static string? TagToChildTypeId(string tagKey, MetadataType parentType)
    {
        if (parentType.Children is null)
        {
            return null;
        }

        foreach (MetadataType childType in parentType.Children.Types.Values)
        {
            if (string.Equals(childType.XmlElementName, tagKey, StringComparison.Ordinal))
            {
                return childType.Id;
            }
        }

        if (parentType.Children.Directories is not null
            && parentType.Children.Directories.TryGetValue(tagKey, out string? byDir))
        {
            return byDir;
        }

        return null;
    }

    private static string GetDefaultSourceOutput(SourceComponent component)
    {
        string baseName = component.FullName.Split('.')[0];
        string relParentDir = MetadataPath.CalculateRelativePath(
            MetadataFormat.Source,
            component.Type,
            parentType: null,
            component.FullName,
            baseName);
        string fileName = $"{baseName}.{component.Type.Suffix ?? string.Empty}{MetadataPath.MetaXmlSuffix}";
        return Path.Combine(relParentDir, fileName);
    }

    private static string GetDefaultChildSourceOutput(
        SourceComponent parent,
        MetadataType childType,
        string childFullName)
    {
        string[] parts = childFullName.Split('.');
        string baseName = parts[0];
        string childName = parts.Length > 1 ? string.Join('.', parts[1..]) : baseName;

        string relParentDir = MetadataPath.CalculateRelativePath(
            MetadataFormat.Source,
            parent.Type,
            parentType: null,
            childFullName,
            baseName);

        string fileName = $"{childName}.{childType.Suffix ?? string.Empty}{MetadataPath.MetaXmlSuffix}";
        return parent.Type.Strategies?.Decomposition == "folderPerType"
            ? Path.Combine(relParentDir, childType.DirectoryName, fileName)
            : Path.Combine(relParentDir, fileName);
    }
}
