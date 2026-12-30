using System.Text;
using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Metadata transformer for <c>Profile</c> components.
/// Mirrors <c>ProfileMetadataTransformer</c> and <c>ProfileMetadataFinalizer</c> from
/// <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class ProfileMetadataTransformer(RegistryAccess registry, ConvertContext context)
    : DefaultMetadataTransformer(registry, context)
{
    private static readonly XNamespace MetadataNs = PackageManifest.MetadataNamespace;

    private static readonly HashSet<string> SingletonTags = new(StringComparer.Ordinal)
    {
        "custom",
        "description",
        "loginHours",
        "userLicense"
    };

    public override IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component)
    {
        string output = GetXmlDestination(MetadataFormat.Metadata, component);
        if (string.IsNullOrEmpty(component.Xml))
        {
            throw new ConversionException(
                $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) does not have an associated metadata xml to parse");
        }

        XDocument doc;
        using (Stream stream = component.Tree.OpenRead(component.Xml))
        {
            doc = MetadataXmlSerializer.LoadDocument(stream);
        }

        XElement root = doc.Root ?? new XElement(MetadataNs + "Profile");

        if (!Context.ProfileMetadata.TryGetValue(output, out ProfileMetadataEntry? entry))
        {
            entry = new ProfileMetadataEntry(component);
            Context.ProfileMetadata[output] = entry;
        }

        entry.Profiles.Add((component, root));

        // Actual Profile XML files are emitted by FinalizeProfileMetadata.
        return [];
    }

    public override IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component) =>
        base.ToSourceFormat(component);

    internal static IReadOnlyList<WriteInfo> FinalizeProfileMetadata(ConvertContext context)
    {
        var writes = new List<WriteInfo>(context.ProfileMetadata.Count);

        foreach ((string output, ProfileMetadataEntry entry) in context.ProfileMetadata)
        {
            XElement merged = MergeProfiles(entry.Profiles);
            writes.Add(WriteInfo.FromUtf8(output, MetadataXmlSerializer.FormatDocument(merged)));
        }

        return writes;
    }

    private static XElement MergeProfiles(List<(SourceComponent Component, XElement ProfileRoot)> profiles)
    {
        var merged = new XElement(MetadataNs + "Profile");

        if (profiles.Count == 1)
        {
            // One source piece: nothing to merge. Keep its entries verbatim (duplicates included).
            XElement single = profiles[0].ProfileRoot;
            CopyRootAttributes(merged, single);
            foreach (XElement child in single.Elements())
            {
                merged.Add(MetadataXmlSerializer.NormalizeElement(child, isRoot: false));
            }

            return merged;
        }

        var mergedByTag = new OrderedDictionary<string, List<XElement>>(StringComparer.Ordinal);
        var seenByTag = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var ownersByTag = new Dictionary<string, SourceComponent>(StringComparer.Ordinal);

        foreach ((SourceComponent component, XElement profileRoot) in profiles)
        {
            CopyRootAttributes(merged, profileRoot);

            foreach (XElement child in profileRoot.Elements())
            {
                string tag = child.Name.LocalName;
                if (!mergedByTag.TryGetValue(tag, out List<XElement>? list))
                {
                    list = [];
                    mergedByTag[tag] = list;
                    seenByTag[tag] = new HashSet<string>(StringComparer.Ordinal);
                }

                HashSet<string> seen = seenByTag[tag];
                string stableKey = ComputeStableElementKey(child);
                if (seen.Contains(stableKey))
                {
                    continue;
                }

                if (SingletonTags.Contains(tag) && list.Count > 0)
                {
                    string ownerXml = ownersByTag.TryGetValue(tag, out SourceComponent? owner)
                        ? owner.Xml ?? string.Empty
                        : string.Empty;
                    throw new ConversionException(
                        $"Profile {component.FullName} has conflicting values for singleton tag {tag} in source paths {ownerXml} and {component.Xml}.");
                }

                list.Add(MetadataXmlSerializer.NormalizeElement(child, isRoot: false));
                seen.Add(stableKey);
                ownersByTag[tag] = component;
            }
        }

        foreach (List<XElement> group in mergedByTag.Values)
        {
            foreach (XElement element in group)
            {
                merged.Add(element);
            }
        }

        return merged;
    }

    private static void CopyRootAttributes(XElement target, XElement source)
    {
        foreach (XAttribute attr in source.Attributes())
        {
            if (attr.IsNamespaceDeclaration && attr.Name.Namespace != XNamespace.Xmlns)
            {
                continue;
            }

            if (target.Attribute(attr.Name) is null)
            {
                target.SetAttributeValue(attr.Name, attr.Value);
            }
        }
    }

    private static string ComputeStableElementKey(XElement element)
    {
        var sb = new StringBuilder();
        AppendStableElementKey(sb, element);
        return sb.ToString();
    }

    private static void AppendStableElementKey(StringBuilder sb, XElement element)
    {
        sb.Append('<');
        sb.Append(element.Name.LocalName);

        var attrs = new List<XAttribute>();
        foreach (XAttribute attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration && attr.Name.Namespace != XNamespace.Xmlns)
            {
                continue;
            }

            attrs.Add(attr);
        }

        if (attrs.Count > 0)
        {
            attrs.Sort((a, b) =>
            {
                int byNs = string.CompareOrdinal(a.Name.NamespaceName, b.Name.NamespaceName);
                return byNs != 0 ? byNs : string.CompareOrdinal(a.Name.LocalName, b.Name.LocalName);
            });

            foreach (XAttribute attr in attrs)
            {
                sb.Append(' ');
                if (!string.IsNullOrEmpty(attr.Name.NamespaceName))
                {
                    sb.Append('{');
                    sb.Append(attr.Name.NamespaceName);
                    sb.Append('}');
                }

                sb.Append(attr.Name.LocalName);
                sb.Append('=');
                sb.Append(attr.Value.Length);
                sb.Append(':');
                sb.Append(attr.Value);
            }
        }

        sb.Append('>');

        var childElements = new List<XElement>(element.Elements());
        if (childElements.Count == 0)
        {
            string text = element.Value.Trim();
            sb.Append('T');
            sb.Append(text.Length);
            sb.Append(':');
            sb.Append(text);
        }
        else
        {
            // Sort children by their rendered key so element key order matches upstream's sorted-object stableKey.
            var childKeys = new List<string>(childElements.Count);
            foreach (XElement child in childElements)
            {
                var childSb = new StringBuilder();
                AppendStableElementKey(childSb, child);
                childKeys.Add(childSb.ToString());
            }

            childKeys.Sort(StringComparer.Ordinal);
            foreach (string childKey in childKeys)
            {
                sb.Append(childKey);
            }
        }

        sb.Append("</");
        sb.Append(element.Name.LocalName);
        sb.Append('>');
    }
}
