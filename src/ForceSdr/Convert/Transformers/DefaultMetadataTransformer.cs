using System.Text.RegularExpressions;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Default metadata transformer that leaves file contents unchanged and maps paths between Source and Metadata API formats.
/// Mirrors <c>DefaultMetadataTransformer</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public partial class DefaultMetadataTransformer(RegistryAccess registry, ConvertContext context) : IMetadataTransformer
{
    protected RegistryAccess Registry { get; } = registry;

    protected ConvertContext Context { get; } = context;

    [GeneratedRegex(@"(.)([a-zA-Z]+)(-meta\.xml)$", RegexOptions.CultureInvariant)]
    private static partial Regex OriginalSuffixRegex();

    public virtual IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component) =>
        GetWriteInfos(component, MetadataFormat.Metadata, mergeWith: null);

    public virtual IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component) =>
        GetWriteInfos(component, MetadataFormat.Source, mergeWith: null);

    public virtual IReadOnlyList<WriteInfo> ToSourceFormat(
        SourceComponent component,
        SourceComponent? mergeWith,
        ComponentSet? mergeSet) =>
        GetWriteInfos(component, MetadataFormat.Source, mergeWith);

    private static List<WriteInfo> GetWriteInfos(
        SourceComponent component,
        MetadataFormat targetFormat,
        SourceComponent? mergeWith)
    {
        var writes = new List<WriteInfo>();

        foreach (string contentPath in component.WalkContent())
        {
            string destination = GetContentDestination(contentPath, targetFormat, component, mergeWith);
            writes.Add(new WriteInfo(destination, () => component.Tree.OpenRead(contentPath)));
        }

        if (!string.IsNullOrEmpty(component.Xml))
        {
            string xmlPath = component.Xml;
            string destination = GetXmlDestination(targetFormat, component, mergeWith);
            writes.Add(new WriteInfo(destination, () => component.Tree.OpenRead(xmlPath)));
        }

        return writes;
    }

    private static string GetContentDestination(
        string sourcePath,
        MetadataFormat targetFormat,
        SourceComponent component,
        SourceComponent? mergeWith)
    {
        if (targetFormat == MetadataFormat.Source && !string.IsNullOrEmpty(mergeWith?.Content))
        {
            if (!string.IsNullOrEmpty(component.Content) && component.Tree.IsDirectory(component.Content))
            {
                string rel = Path.GetRelativePath(component.Content, sourcePath);
                return Path.Combine(mergeWith.Content, rel);
            }

            return mergeWith.Content;
        }

        return component.GetPackageRelativePath(sourcePath, targetFormat);
    }

    public static string GetXmlDestination(
        MetadataFormat targetFormat,
        SourceComponent component,
        SourceComponent? mergeWith = null)
    {
        if (targetFormat == MetadataFormat.Source && !string.IsNullOrEmpty(mergeWith?.Xml))
        {
            return mergeWith.Xml;
        }

        if (string.IsNullOrEmpty(component.Xml))
        {
            throw new ConversionException(
                $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) does not have an associated metadata xml to parse");
        }

        MetadataType type = component.Type;
        string destination = component.GetPackageRelativePath(component.Xml, targetFormat);

        if (string.IsNullOrEmpty(component.Content) && type.Id != "digitalexperiencebundle")
        {
            if (targetFormat == MetadataFormat.Metadata)
            {
                if (!string.IsNullOrEmpty(type.FolderContentType))
                {
                    if (!string.IsNullOrEmpty(type.Suffix))
                    {
                        destination = destination.Replace($".{type.Suffix}", string.Empty, StringComparison.Ordinal);
                    }
                }
                else
                {
                    int metaIndex = destination.LastIndexOf(MetadataPath.MetaXmlSuffix, StringComparison.Ordinal);
                    if (metaIndex >= 0)
                    {
                        destination = destination[..metaIndex];
                    }
                }
            }
            else
            {
                destination = !string.IsNullOrEmpty(type.FolderContentType)
                    ? destination.Replace(
                        MetadataPath.MetaXmlSuffix,
                        $".{type.Suffix ?? string.Empty}{MetadataPath.MetaXmlSuffix}",
                        StringComparison.Ordinal)
                    : $"{destination}{MetadataPath.MetaXmlSuffix}";
            }
        }
        else if (!string.IsNullOrEmpty(type.Suffix))
        {
            if (type.Name == "Document"
                && targetFormat == MetadataFormat.Metadata
                && !string.IsNullOrEmpty(component.Content))
            {
                string targetSuffix = $".{MetadataPath.ExtName(component.Content)}{MetadataPath.MetaXmlSuffix}";
                string sourceSuffix = $".{type.Suffix}{MetadataPath.MetaXmlSuffix}";
                if (destination.EndsWith(sourceSuffix, StringComparison.Ordinal))
                {
                    destination = $"{destination[..^sourceSuffix.Length]}{targetSuffix}";
                }
            }
            else
            {
                destination = OriginalSuffixRegex().Replace(
                    destination,
                    $"$1{type.Suffix}{MetadataPath.MetaXmlSuffix}",
                    1);
            }
        }

        if (!string.IsNullOrEmpty(type.LegacySuffix)
            && !string.IsNullOrEmpty(type.Suffix)
            && destination.Contains(type.LegacySuffix, StringComparison.Ordinal))
        {
            destination = destination.Replace(type.LegacySuffix, type.Suffix, StringComparison.Ordinal);
        }

        return destination;
    }
}
