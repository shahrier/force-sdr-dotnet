using System.Text;
using System.Xml;

namespace ForceSdr.Collections;

/// <summary>
/// Thrown when a Salesforce manifest (<c>package.xml</c> / <c>destructiveChanges*.xml</c>) is invalid.
/// </summary>
public sealed class InvalidManifestException : Exception
{
    public InvalidManifestException(string message)
        : base(message)
    {
    }

    public InvalidManifestException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Represents a single <c>&lt;types&gt;</c> block inside a Salesforce package manifest.
/// </summary>
public sealed record PackageTypeMembers(string Name, IReadOnlyList<string> Members);

/// <summary>
/// Object representation of a Salesforce <c>package.xml</c> or <c>destructiveChanges*.xml</c> manifest.
/// </summary>
public sealed record PackageManifest(
    IReadOnlyList<PackageTypeMembers> Types,
    string Version,
    string? FullName = null)
{
    /// <summary>
    /// Default Salesforce Metadata API version baseline for ForceSdr (Winter '27).
    /// </summary>
    public const string DefaultApiVersion = "68.0";

    /// <summary>
    /// Official Salesforce Metadata API XML namespace.
    /// </summary>
    public const string MetadataNamespace = "http://soap.sforce.com/2006/04/metadata";

    /// <summary>
    /// Serializes this manifest to UTF-8 XML matching <c>@salesforce/source-deploy-retrieve</c> output format.
    /// </summary>
    public string ToXml(int indentation = 4)
    {
        if (indentation < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(indentation), "Indentation must be non-negative.");
        }

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = new string(' ', indentation),
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            OmitXmlDeclaration = true
        };

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");

        using (XmlWriter writer = XmlWriter.Create(sb, settings))
        {
            writer.WriteStartElement("Package", MetadataNamespace);

            foreach (PackageTypeMembers typeEntry in Types)
            {
                writer.WriteStartElement("types", MetadataNamespace);
                foreach (string member in typeEntry.Members)
                {
                    writer.WriteElementString("members", MetadataNamespace, member);
                }

                writer.WriteElementString("name", MetadataNamespace, typeEntry.Name);
                writer.WriteEndElement();
            }

            writer.WriteElementString("version", MetadataNamespace, Version);
            if (!string.IsNullOrEmpty(FullName))
            {
                writer.WriteElementString("fullName", MetadataNamespace, FullName);
            }

            writer.WriteEndElement();
        }

        sb.Append('\n');
        return sb.ToString();
    }
}
