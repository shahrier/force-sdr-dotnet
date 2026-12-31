using System.Text;
using System.Xml;
using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Registry;

namespace ForceSdr.Convert;

/// <summary>
/// Safe, Native-AOT-compatible XML loading and formatting helpers for metadata conversion.
/// </summary>
internal static class MetadataXmlSerializer
{
    private static readonly XNamespace MetadataNs = PackageManifest.MetadataNamespace;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static XDocument LoadDocument(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        using XmlReader reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader);
    }

    public static XDocument LoadDocument(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        return LoadDocument(ms);
    }

    public static string FormatDocument(XElement root, int indentation = 4)
    {
        XElement normalized = NormalizeElement(root, isRoot: true);

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = new string(' ', indentation),
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            Encoding = Utf8NoBom,
            OmitXmlDeclaration = true
        };

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");

        using (XmlWriter writer = XmlWriter.Create(sb, settings))
        {
            WriteElement(writer, normalized);
        }

        sb.Append('\n');
        return sb.ToString();
    }

    private static void WriteElement(XmlWriter writer, XElement element)
    {
        writer.WriteStartElement(null, element.Name.LocalName, MetadataNs.NamespaceName);

        foreach (XAttribute attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration)
            {
                if (attr.Name.Namespace == XNamespace.Xmlns)
                {
                    writer.WriteAttributeString("xmlns", attr.Name.LocalName, null, attr.Value);
                }

                continue;
            }

            if (attr.Name.Namespace == XNamespace.None)
            {
                writer.WriteAttributeString(attr.Name.LocalName, attr.Value);
            }
            else
            {
                string? prefix = element.GetPrefixOfNamespace(attr.Name.Namespace)
                    ?? writer.LookupPrefix(attr.Name.NamespaceName);
                writer.WriteAttributeString(prefix, attr.Name.LocalName, attr.Name.NamespaceName, attr.Value);
            }
        }

        bool hasChildElements = element.HasElements;
        foreach (XNode node in element.Nodes())
        {
            switch (node)
            {
                case XElement child:
                    WriteElement(writer, child);
                    break;

                case XCData cdata:
                    writer.WriteCData(cdata.Value);
                    break;

                case XText text:
                    if (hasChildElements && string.IsNullOrWhiteSpace(text.Value))
                    {
                        break;
                    }

                    writer.WriteRaw(EscapeXmlText(text.Value));
                    break;

                case XComment comment:
                    writer.WriteComment(comment.Value);
                    break;
            }
        }

        writer.WriteFullEndElement();
    }

    private static string EscapeXmlText(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        StringBuilder? sb = null;
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            string? replacement = ch switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '\'' => "&apos;",
                '"' => "&quot;",
                '\r' => "\n",
                _ => null
            };

            if (replacement is null)
            {
                sb?.Append(ch);
                continue;
            }

            sb ??= new StringBuilder(value.Length + 8).Append(value, 0, i);
            sb.Append(replacement);
            if (ch == '\r' && i + 1 < value.Length && value[i + 1] == '\n')
            {
                i++;
            }
        }

        return sb is null ? value : sb.ToString();
    }

    public static XElement CreateMetadataRoot(string rootLocalName, IEnumerable<XElement> children)
    {
        var root = new XElement(MetadataNs + rootLocalName);
        foreach (XElement child in children)
        {
            root.Add(NormalizeElement(child, isRoot: false));
        }

        return root;
    }

    public static XElement NormalizeElement(XElement source, bool isRoot)
    {
        XName name = MetadataNs + source.Name.LocalName;
        var element = new XElement(name);

        foreach (XAttribute attr in source.Attributes())
        {
            if (attr.IsNamespaceDeclaration && attr.Name.Namespace != XNamespace.Xmlns)
            {
                continue;
            }

            element.SetAttributeValue(attr.Name, attr.Value);
        }

        if (isRoot && element.Attribute("xmlns") is null)
        {
            // XElement automatically emits xmlns="..." when saving a namespaced root element.
        }

        foreach (XNode node in source.Nodes())
        {
            switch (node)
            {
                case XElement child:
                    element.Add(NormalizeElement(child, isRoot: false));
                    break;

                case XCData cdata:
                    element.Add(new XCData(cdata.Value));
                    break;

                case XText text:
                    element.Add(new XText(text.Value));
                    break;

                case XComment comment:
                    element.Add(new XComment(comment.Value));
                    break;
            }
        }

        return element;
    }

    public static string GetXmlElementName(MetadataType metadataType) =>
        !string.IsNullOrEmpty(metadataType.XmlElementName)
            ? metadataType.XmlElementName
            : metadataType.DirectoryName;

    public static string? ExtractUniqueElementValue(XElement element, string? uniqueIdElement)
    {
        if (!string.IsNullOrEmpty(uniqueIdElement))
        {
            string? explicitVal = GetDirectChildValue(element, uniqueIdElement);
            if (!string.IsNullOrEmpty(explicitVal))
            {
                return explicitVal;
            }
        }

        return GetDirectChildValue(element, "fullName")
            ?? GetDirectChildValue(element, "name");
    }

    public static string? GetDirectChildValue(XElement parent, string localName)
    {
        foreach (XElement child in parent.Elements())
        {
            if (string.Equals(child.Name.LocalName, localName, StringComparison.Ordinal))
            {
                return child.Value;
            }
        }

        return null;
    }
}
