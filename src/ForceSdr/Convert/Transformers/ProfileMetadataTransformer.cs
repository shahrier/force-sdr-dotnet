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

    private static readonly Dictionary<string, string> IdentityFields = new(StringComparer.Ordinal)
    {
        ["applicationVisibilities"] = "application",
        ["categoryGroupVisibilities"] = "dataCategoryGroup",
        ["classAccesses"] = "apexClass",
        ["customMetadataTypeAccesses"] = "name",
        ["customPermissions"] = "name",
        ["customSettingAccesses"] = "name",
        ["externalDataSourceAccesses"] = "externalDataSource",
        ["fieldPermissions"] = "field",
        ["flowAccesses"] = "flow",
        ["objectPermissions"] = "object",
        ["pageAccesses"] = "apexPage",
        ["recordTypeVisibilities"] = "recordType",
        ["tabVisibilities"] = "tab",
        ["userPermissions"] = "name"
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

    public override IReadOnlyList<WriteInfo> ToSourceFormat(
        SourceComponent component,
        SourceComponent? mergeWith,
        ComponentSet? mergeSet)
    {
        if (mergeSet is null || mergeWith is null)
        {
            return base.ToSourceFormat(component, mergeWith, mergeSet);
        }

        if (string.IsNullOrEmpty(component.Xml))
        {
            throw new ConversionException(
                $"SourceComponent {component.FullName} (metadata type = {component.Type.Name}) does not have an associated metadata xml to parse");
        }

        if (!Context.ProfileSourceMerge.TryGetValue(component.FullName, out ProfileSourceMergeEntry? state))
        {
            using Stream incomingStream = component.Tree.OpenRead(component.Xml);
            XDocument incomingDoc = MetadataXmlSerializer.LoadDocument(incomingStream);
            XElement incomingRoot = incomingDoc.Root ?? new XElement(MetadataNs + "Profile");
            state = new ProfileSourceMergeEntry(component, incomingRoot);
            Context.ProfileSourceMerge[component.FullName] = state;
        }

        RegisterLocalFragment(state, mergeWith);
        foreach (SourceComponent sibling in mergeSet.GetSourceComponents(new MetadataMember(component.FullName, component.Type.Name)))
        {
            RegisterLocalFragment(state, sibling);
        }

        return [];
    }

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

    internal static IReadOnlyList<WriteInfo> FinalizeProfileSourceMerge(ConvertContext context, string defaultDirectory)
    {
        var writes = new List<WriteInfo>();

        foreach (ProfileSourceMergeEntry state in context.ProfileSourceMerge.Values)
        {
            string defaultOutput = Path.GetFullPath(Path.Combine(
                defaultDirectory,
                GetXmlDestination(MetadataFormat.Source, state.IncomingComponent)));

            var fragments = state.Locals.Values.ToList();
            ProfileSourceFragment? defaultFragment = null;

            if (File.Exists(defaultOutput))
            {
                defaultFragment = fragments.FirstOrDefault(f =>
                    !string.IsNullOrEmpty(f.Component.Xml)
                    && string.Equals(Path.GetFullPath(f.Component.Xml), defaultOutput, StringComparison.Ordinal));
                if (defaultFragment is null)
                {
                    var fsTree = new FileSystemTreeContainer();
                    using Stream existingStream = fsTree.OpenRead(defaultOutput);
                    XDocument existingDoc = MetadataXmlSerializer.LoadDocument(existingStream);
                    var defaultComponent = new SourceComponent(
                        state.IncomingComponent.FullName,
                        state.IncomingComponent.Type,
                        fsTree,
                        xml: defaultOutput);
                    defaultFragment = new ProfileSourceFragment(
                        defaultComponent,
                        existingDoc.Root ?? new XElement(MetadataNs + "Profile"));
                    fragments.Add(defaultFragment);
                }
            }

            foreach (XElement incomingEntry in state.IncomingProfile.Elements())
            {
                string tag = incomingEntry.Name.LocalName;
                var owners = fragments
                    .Where(f => f.Profile.Elements().Any(local =>
                        string.Equals(local.Name.LocalName, tag, StringComparison.Ordinal)
                        && EntriesMatch(tag, local, incomingEntry)))
                    .ToList();

                if (owners.Count > 0)
                {
                    foreach (ProfileSourceFragment owner in owners)
                    {
                        ReplaceEntry(owner, tag, incomingEntry);
                    }
                }
                else
                {
                    if (defaultFragment is null)
                    {
                        var defaultComponent = new SourceComponent(
                            state.IncomingComponent.FullName,
                            state.IncomingComponent.Type,
                            new FileSystemTreeContainer(),
                            xml: defaultOutput);
                        defaultFragment = new ProfileSourceFragment(defaultComponent, new XElement(MetadataNs + "Profile"));
                        fragments.Add(defaultFragment);
                    }

                    AppendEntry(defaultFragment, tag, incomingEntry);
                }
            }

            foreach (ProfileSourceFragment touched in fragments.Where(f => f.Touched))
            {
                CopyRootAttributes(touched.Profile, state.IncomingProfile);
                if (!string.IsNullOrEmpty(touched.Component.Xml))
                {
                    writes.Add(WriteInfo.FromUtf8(
                        touched.Component.Xml,
                        MetadataXmlSerializer.FormatDocument(touched.Profile)));
                }
            }
        }

        return writes;
    }

    private static void RegisterLocalFragment(ProfileSourceMergeEntry state, SourceComponent localComponent)
    {
        if (string.IsNullOrEmpty(localComponent.Xml))
        {
            return;
        }

        string resolved = Path.GetFullPath(localComponent.Xml);
        if (state.Locals.ContainsKey(resolved))
        {
            return;
        }

        using Stream stream = localComponent.Tree.OpenRead(localComponent.Xml);
        XDocument doc = MetadataXmlSerializer.LoadDocument(stream);
        XElement root = doc.Root ?? new XElement(MetadataNs + "Profile");
        state.Locals[resolved] = new ProfileSourceFragment(localComponent, root);
    }

    private static string? GetEntryIdentity(string tag, XElement entry)
    {
        if (SingletonTags.Contains(tag))
        {
            return tag;
        }

        if (string.Equals(tag, "layoutAssignments", StringComparison.Ordinal))
        {
            string? recordType = MetadataXmlSerializer.GetDirectChildValue(entry, "recordType");
            if (recordType is not null)
            {
                return $"recordType:{recordType}";
            }

            string? layout = MetadataXmlSerializer.GetDirectChildValue(entry, "layout");
            if (layout is not null)
            {
                int dash = layout.IndexOf('-');
                string sobject = dash >= 0 ? layout[..dash] : layout;
                return $"default:{sobject}";
            }

            return null;
        }

        if (string.Equals(tag, "loginIpRanges", StringComparison.Ordinal))
        {
            string? startAddress = MetadataXmlSerializer.GetDirectChildValue(entry, "startAddress");
            string? endAddress = MetadataXmlSerializer.GetDirectChildValue(entry, "endAddress");
            return startAddress is not null && endAddress is not null
                ? $"{startAddress}:{endAddress}"
                : null;
        }

        if (string.Equals(tag, "profileActionOverrides", StringComparison.Ordinal))
        {
            string actionName = MetadataXmlSerializer.GetDirectChildValue(entry, "actionName") ?? string.Empty;
            string formFactor = MetadataXmlSerializer.GetDirectChildValue(entry, "formFactor") ?? string.Empty;
            string pageOrSobject = MetadataXmlSerializer.GetDirectChildValue(entry, "pageOrSobjectType") ?? string.Empty;
            string recordType = MetadataXmlSerializer.GetDirectChildValue(entry, "recordType") ?? string.Empty;
            return $"{actionName}:{formFactor}:{pageOrSobject}:{recordType}";
        }

        if (IdentityFields.TryGetValue(tag, out string? field))
        {
            return MetadataXmlSerializer.GetDirectChildValue(entry, field);
        }

        return null;
    }

    private static bool EntriesMatch(string tag, XElement local, XElement incoming)
    {
        string? localId = GetEntryIdentity(tag, local);
        string? incomingId = GetEntryIdentity(tag, incoming);
        if (localId is not null && incomingId is not null)
        {
            return string.Equals(localId, incomingId, StringComparison.Ordinal);
        }

        return string.Equals(ComputeStableElementKey(local), ComputeStableElementKey(incoming), StringComparison.Ordinal);
    }

    private static void ReplaceEntry(ProfileSourceFragment fragment, string tag, XElement incoming)
    {
        string incomingKey = ComputeStableElementKey(incoming);
        foreach (XElement existing in fragment.Profile.Elements().ToList())
        {
            if (!string.Equals(existing.Name.LocalName, tag, StringComparison.Ordinal))
            {
                continue;
            }

            if (!EntriesMatch(tag, existing, incoming))
            {
                continue;
            }

            if (!string.Equals(ComputeStableElementKey(existing), incomingKey, StringComparison.Ordinal))
            {
                existing.ReplaceWith(MetadataXmlSerializer.NormalizeElement(incoming, isRoot: false));
                fragment.Touched = true;
            }
        }
    }

    private static void AppendEntry(ProfileSourceFragment fragment, string tag, XElement incoming)
    {
        XElement normalized = MetadataXmlSerializer.NormalizeElement(incoming, isRoot: false);
        if (SingletonTags.Contains(tag))
        {
            XElement? existing = fragment.Profile.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, tag, StringComparison.Ordinal));
            if (existing is not null)
            {
                existing.ReplaceWith(normalized);
                fragment.Touched = true;
                return;
            }
        }

        fragment.Profile.Add(normalized);
        fragment.Touched = true;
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
