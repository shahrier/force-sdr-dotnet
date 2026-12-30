using System.Xml.Linq;
using ForceSdr.Resolve;

namespace ForceSdr.Convert;

/// <summary>
/// Tracks a decomposed or non-decomposed parent component and its child components during recomposition.
/// </summary>
internal sealed class RecompositionEntry(SourceComponent parent)
{
    public SourceComponent Parent { get; set; } = parent;

    public List<SourceComponent> Children { get; } = [];
}

/// <summary>
/// Tracks non-decomposed child XML elements (for example, <c>CustomLabel</c> entries) during MDAPI -> Source conversion.
/// </summary>
internal sealed class NonDecompositionState
{
    public SourceComponent? ExampleComponent { get; set; }

    public OrderedDictionary<string, XElement> ChildrenByUniqueElement { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Tracks one or more source fragments for a single MDAPI <c>Profile</c> output path.
/// </summary>
internal sealed class ProfileMetadataEntry(SourceComponent component)
{
    public SourceComponent Component { get; } = component;

    public List<(SourceComponent Component, XElement ProfileRoot)> Profiles { get; } = [];
}

/// <summary>
/// Mutable transaction state shared across transformers during a single <see cref="MetadataConverter"/> run.
/// </summary>
public sealed class ConvertContext
{
    internal OrderedDictionary<string, RecompositionEntry> Recomposition { get; } = new(StringComparer.Ordinal);

    internal NonDecompositionState NonDecomposition { get; } = new();

    internal OrderedDictionary<string, ProfileMetadataEntry> ProfileMetadata { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, XElement> ParentXmlCache { get; } = new(StringComparer.Ordinal);
}
