using System.Xml.Linq;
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

    internal static IReadOnlyList<WriteInfo> FinalizeNonDecomposition(ConvertContext context)
    {
        NonDecompositionState state = context.NonDecomposition;
        if (state.ChildrenByUniqueElement.Count == 0 || state.ExampleComponent is null)
        {
            return [];
        }

        SourceComponent example = state.ExampleComponent;
        string elementName = MetadataXmlSerializer.GetXmlElementName(example.Type);
        XElement root = MetadataXmlSerializer.CreateMetadataRoot(
            example.Type.Name,
            state.ChildrenByUniqueElement.Values.Select(el =>
            {
                var clone = MetadataXmlSerializer.NormalizeElement(el, isRoot: false);
                if (!string.Equals(clone.Name.LocalName, elementName, StringComparison.Ordinal))
                {
                    clone.Name = el.Name.Namespace + elementName;
                }

                return clone;
            }));

        string baseName = example.FullName.Split('.')[0];
        string relDir = MetadataPath.CalculateRelativePath(
            MetadataFormat.Source,
            example.Type,
            parentType: null,
            example.FullName,
            string.Empty);
        string outputPath = Path.Combine(
            relDir,
            $"{baseName}.{example.Type.Suffix ?? string.Empty}{MetadataPath.MetaXmlSuffix}");

        return [WriteInfo.FromUtf8(outputPath, MetadataXmlSerializer.FormatDocument(root))];
    }
}
