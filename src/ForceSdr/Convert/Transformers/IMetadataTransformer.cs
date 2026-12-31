using ForceSdr.Collections;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Strategy interface for transforming a <see cref="SourceComponent"/> between Source and Metadata API layouts.
/// </summary>
public interface IMetadataTransformer
{
    IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component);

    IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component);

    IReadOnlyList<WriteInfo> ToSourceFormat(SourceComponent component, SourceComponent? mergeWith, ComponentSet? mergeSet) =>
        ToSourceFormat(component);
}
