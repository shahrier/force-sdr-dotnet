using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Metadata transformer for the <c>decomposePermissionSet</c> GA preset.
/// Splits MDAPI <c>.permissionset</c> into a top-level file, per-type subfiles, and per-object
/// <c>objectSettings/&lt;Object&gt;.objectSettings-meta.xml</c> files, and recomposes them back.
/// Mirrors <c>decomposedPermissionSetTransformer.ts</c> and <c>decomposedPermissionSetFinalizer.ts</c>
/// from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class DecomposedPermissionSetTransformer(RegistryAccess registry, ConvertContext context)
    : DefaultMetadataTransformer(registry, context)
{
    private static readonly XNamespace MetadataNs = PackageManifest.MetadataNamespace;

    public override IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component)
    {
        Context.DecomposedPermissionSet.PermissionSetType ??= Registry.GetTypeByName("PermissionSet");

        if (!Context.DecomposedPermissionSet.ParentToChildren.TryGetValue(component.FullName, out List<XElement>? bucket))
        {
            bucket = [];
            Context.DecomposedPermissionSet.ParentToChildren[component.FullName] = bucket;
        }

        foreach (SourceComponent child in component.GetChildren())
        {
            AppendXmlChildren(bucket, child);
        }

        if (!string.IsNullOrEmpty(component.Xml))
        {
            AppendXmlChildren(bucket, component);
        }

        return [];
    }

    public override IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component) =>
        ToSourceFormat(component, mergeWith: null, mergeSet: null);

    public override IReadOnlyList<WriteInfo> ToSourceFormat(
        SourceComponent component,
        SourceComponent? mergeWith,
        ComponentSet? mergeSet)
    {
        if (string.IsNullOrEmpty(component.Xml))
        {
            return [];
        }

        string baseDir = !string.IsNullOrEmpty(mergeWith?.Content)
            ? mergeWith.Content
            : MetadataPath.CalculateRelativePath(
                MetadataFormat.Source,
                component.Type,
                parentType: null,
                component.FullName,
                component.Name);

        string parentOutput = Path.Combine(
            baseDir,
            $"{component.Name}.{component.Type.Suffix ?? "permissionset"}{MetadataPath.MetaXmlSuffix}");
        if (component.ForceIgnore.Denies(parentOutput))
        {
            return [];
        }

        using Stream stream = component.Tree.OpenRead(component.Xml);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        XElement? root = doc.Root;
        if (root is null)
        {
            return [];
        }

        var parentElements = new List<XElement>();
        var topLevelBuckets = new OrderedDictionary<string, List<XElement>>(StringComparer.Ordinal);
        var objectSettingsBuckets = new OrderedDictionary<string, List<XElement>>(StringComparer.Ordinal);

        IReadOnlyDictionary<string, string>? childDirectories = component.Type.Children?.Directories;
        IReadOnlyDictionary<string, MetadataType>? childTypes = component.Type.Children?.Types;

        foreach (XElement element in root.Elements())
        {
            string tag = element.Name.LocalName;
            if (childDirectories is null
                || childTypes is null
                || !childDirectories.TryGetValue(tag, out string? childTypeId)
                || !childTypes.TryGetValue(childTypeId, out MetadataType? childType))
            {
                parentElements.Add(MetadataXmlSerializer.NormalizeElement(element, isRoot: false));
                continue;
            }

            if (string.IsNullOrEmpty(childType.DirectoryName))
            {
                string fileName = $"{component.Name}.{childType.Suffix ?? childType.Id}{MetadataPath.MetaXmlSuffix}";
                string output = Path.Combine(baseDir, fileName);
                if (!topLevelBuckets.TryGetValue(output, out List<XElement>? list))
                {
                    list = [];
                    topLevelBuckets[output] = list;
                }

                list.Add(MetadataXmlSerializer.NormalizeElement(element, isRoot: false));
            }
            else
            {
                string? uniqueValue = !string.IsNullOrEmpty(childType.UniqueIdElement)
                    ? MetadataXmlSerializer.GetDirectChildValue(element, childType.UniqueIdElement)
                    : null;
                string entryName = string.IsNullOrEmpty(uniqueValue)
                    ? component.Name
                    : uniqueValue.Split('.')[0];

                if (entryName.StartsWith("standard-", StringComparison.Ordinal))
                {
                    entryName = entryName["standard-".Length..];
                }

                string fileName = $"{entryName}.{childType.Suffix ?? "objectSettings"}{MetadataPath.MetaXmlSuffix}";
                string output = Path.Combine(baseDir, childType.DirectoryName, fileName);
                if (!objectSettingsBuckets.TryGetValue(output, out List<XElement>? list))
                {
                    list = [];
                    objectSettingsBuckets[output] = list;
                }

                list.Add(MetadataXmlSerializer.NormalizeElement(element, isRoot: false));
            }
        }

        var writes = new List<WriteInfo>(1 + topLevelBuckets.Count + objectSettingsBuckets.Count);

        foreach ((string output, List<XElement> elements) in topLevelBuckets)
        {
            if (component.ForceIgnore.Accepts(output, isDirectory: false))
            {
                XElement subRoot = MetadataXmlSerializer.CreateMetadataRoot(component.Type.Name, elements);
                writes.Add(WriteInfo.FromUtf8(output, MetadataXmlSerializer.FormatDocument(subRoot)));
            }
        }

        foreach ((string output, List<XElement> elements) in objectSettingsBuckets)
        {
            if (component.ForceIgnore.Accepts(output, isDirectory: false))
            {
                XElement objRoot = MetadataXmlSerializer.CreateMetadataRoot(component.Type.Name, elements);
                writes.Add(WriteInfo.FromUtf8(output, MetadataXmlSerializer.FormatDocument(objRoot)));
            }
        }

        XElement parentRoot = MetadataXmlSerializer.CreateMetadataRoot(component.Type.Name, parentElements);
        writes.Add(WriteInfo.FromUtf8(parentOutput, MetadataXmlSerializer.FormatDocument(parentRoot)));
        return writes;
    }

    internal static IReadOnlyList<WriteInfo> FinalizeDecomposedPermissionSets(ConvertContext context)
    {
        DecomposedPermissionSetState state = context.DecomposedPermissionSet;
        if (state.ParentToChildren.Count == 0 || state.PermissionSetType is null)
        {
            return [];
        }

        var writes = new List<WriteInfo>(state.ParentToChildren.Count);
        foreach ((string parentFullName, List<XElement> allElements) in state.ParentToChildren)
        {
            var grouped = new OrderedDictionary<string, List<XElement>>(StringComparer.Ordinal);
            foreach (XElement el in allElements)
            {
                string tag = el.Name.LocalName;
                if (!grouped.TryGetValue(tag, out List<XElement>? list))
                {
                    list = [];
                    grouped[tag] = list;
                }

                list.Add(el);
            }

            var ordered = new List<XElement>(allElements.Count);
            foreach (List<XElement> list in grouped.Values)
            {
                ordered.AddRange(list);
            }

            XElement root = MetadataXmlSerializer.CreateMetadataRoot("PermissionSet", ordered);
            string output = Path.Combine(
                state.PermissionSetType.DirectoryName,
                $"{parentFullName}.{state.PermissionSetType.Suffix ?? "permissionset"}");
            writes.Add(WriteInfo.FromUtf8(output, MetadataXmlSerializer.FormatDocument(root)));
        }

        return writes;
    }

    private static void AppendXmlChildren(List<XElement> target, SourceComponent source)
    {
        if (string.IsNullOrEmpty(source.Xml))
        {
            return;
        }

        using Stream stream = source.Tree.OpenRead(source.Xml);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        if (doc.Root is null)
        {
            return;
        }

        foreach (XElement child in doc.Root.Elements())
        {
            target.Add(MetadataXmlSerializer.NormalizeElement(child, isRoot: false));
        }
    }
}
