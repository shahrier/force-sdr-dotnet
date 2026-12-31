using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Metadata transformer for the <c>decomposeCustomLabels</c> GA preset.
/// Splits MDAPI <c>CustomLabels.labels</c> into individual <c>.label-meta.xml</c> files and recomposes them back.
/// Mirrors <c>decomposeLabelsTransformer.ts</c> and <c>decomposedLabelsFinalizer.ts</c> from
/// <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class DecomposedLabelsTransformer(RegistryAccess registry, ConvertContext context)
    : DefaultMetadataTransformer(registry, context)
{
    private static readonly XNamespace MetadataNs = PackageManifest.MetadataNamespace;

    public override IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component)
    {
        if (!string.Equals(component.Type.Id, "customlabel", StringComparison.Ordinal))
        {
            return base.ToMetadataFormat(component);
        }

        if (string.IsNullOrEmpty(component.Xml))
        {
            throw new ConversionException(
                $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) does not have an associated metadata xml to parse");
        }

        Context.DecomposedLabels.CustomLabelsType ??= Registry.GetTypeByName("CustomLabels");

        using Stream stream = component.Tree.OpenRead(component.Xml);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        XElement root = doc.Root ?? new XElement(MetadataNs + "CustomLabel");
        var labelEl = new XElement(MetadataNs + "labels");
        foreach (XElement child in root.Elements())
        {
            labelEl.Add(MetadataXmlSerializer.NormalizeElement(child, isRoot: false));
        }

        Context.DecomposedLabels.CustomLabelByFullName[component.FullName] = labelEl;
        return [];
    }

    public override IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component) =>
        ToSourceFormat(component, mergeWith: null, mergeSet: null);

    public override IReadOnlyList<WriteInfo> ToSourceFormat(
        SourceComponent component,
        SourceComponent? mergeWith,
        ComponentSet? mergeSet)
    {
        if (!string.Equals(component.Type.Id, "customlabels", StringComparison.Ordinal))
        {
            return base.ToSourceFormat(component, mergeWith, mergeSet);
        }

        if (string.IsNullOrEmpty(component.Xml))
        {
            return [];
        }

        MetadataType labelType = Registry.GetTypeByName("CustomLabel");
        using Stream stream = component.Tree.OpenRead(component.Xml);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        XElement? root = doc.Root;
        if (root is null)
        {
            return [];
        }

        var writes = new List<WriteInfo>();
        foreach (XElement labelEl in root.Elements())
        {
            if (!string.Equals(labelEl.Name.LocalName, "labels", StringComparison.Ordinal))
            {
                continue;
            }

            string? fullName = MetadataXmlSerializer.GetDirectChildValue(labelEl, "fullName");
            if (string.IsNullOrEmpty(fullName))
            {
                continue;
            }

            string? existingPath = mergeSet?
                .GetComponentFilenames(new MetadataMember(fullName, labelType.Name))
                .FirstOrDefault();

            string output = !string.IsNullOrEmpty(existingPath)
                ? existingPath
                : MetadataPath.CalculateRelativePath(
                    MetadataFormat.Source,
                    labelType,
                    parentType: null,
                    fullName,
                    $"{fullName}.label-meta.xml");

            XElement labelRoot = MetadataXmlSerializer.CreateMetadataRoot("CustomLabel", labelEl.Elements());
            writes.Add(WriteInfo.FromUtf8(output, MetadataXmlSerializer.FormatDocument(labelRoot)));
        }

        return writes;
    }

    internal static IReadOnlyList<WriteInfo> FinalizeDecomposedLabels(ConvertContext context)
    {
        DecomposedLabelsState state = context.DecomposedLabels;
        if (state.CustomLabelByFullName.Count == 0 || state.CustomLabelsType is null)
        {
            return [];
        }

        List<XElement> sorted = state.CustomLabelByFullName
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Value)
            .ToList();

        XElement root = MetadataXmlSerializer.CreateMetadataRoot("CustomLabels", sorted);
        string output = Path.Combine(state.CustomLabelsType.DirectoryName, "CustomLabels.labels");
        return [WriteInfo.FromUtf8(output, MetadataXmlSerializer.FormatDocument(root))];
    }
}
