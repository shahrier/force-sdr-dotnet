using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Creates the appropriate <see cref="IMetadataTransformer"/> for a <see cref="SourceComponent"/>.
/// </summary>
public sealed class MetadataTransformerFactory
{
    private readonly RegistryAccess _registry;
    private readonly ConvertContext _context;

    public MetadataTransformerFactory(RegistryAccess registry, ConvertContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(registry);

        _registry = registry;
        _context = context ?? new ConvertContext();
    }

    public IMetadataTransformer GetTransformer(SourceComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);

        MetadataType type = component.Parent?.Type ?? component.Type;
        string? transformerId = type.Strategies?.Transformer;

        return transformerId switch
        {
            "standard" or null => new DefaultMetadataTransformer(_registry, _context),
            "decomposed" => new DecomposedMetadataTransformer(_registry, _context),
            "nonDecomposed" => new NonDecomposedMetadataTransformer(_registry, _context),
            "staticResource" => new StaticResourceMetadataTransformer(_registry, _context),
            "uiBundle" => new UiBundleMetadataTransformer(_registry, _context),
            "profile" => new ProfileMetadataTransformer(_registry, _context),
            "decomposedLabels" => new DecomposedLabelsTransformer(_registry, _context),
            "decomposedPermissionSet" => new DecomposedPermissionSetTransformer(_registry, _context),
            _ => throw new NotSupportedException(
                $"Metadata transformer '{transformerId}' for metadata type '{type.Name}' is not implemented in ForceSdr.")
        };
    }
}
