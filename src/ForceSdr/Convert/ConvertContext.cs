using System.Xml.Linq;
using ForceSdr.Registry;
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
/// Mutable local fragment state for MDAPI -> Source <c>Profile</c> merge conversion.
/// </summary>
internal sealed class ProfileSourceFragment(SourceComponent component, XElement profile)
{
    public SourceComponent Component { get; } = component;

    public XElement Profile { get; } = profile;

    public bool Touched { get; set; }
}

/// <summary>
/// Tracks an incoming MDAPI <c>Profile</c> and all local source fragments participating in merge conversion.
/// </summary>
internal sealed class ProfileSourceMergeEntry(SourceComponent incomingComponent, XElement incomingProfile)
{
    public SourceComponent IncomingComponent { get; } = incomingComponent;

    public XElement IncomingProfile { get; } = incomingProfile;

    public OrderedDictionary<string, ProfileSourceFragment> Locals { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Tracks decomposed <c>CustomLabel</c> files during Source -> Metadata recomposition.
/// </summary>
internal sealed class DecomposedLabelsState
{
    public MetadataType? CustomLabelsType { get; set; }

    public OrderedDictionary<string, XElement> CustomLabelByFullName { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Tracks decomposed <c>PermissionSet</c> fragments during Source -> Metadata recomposition.
/// </summary>
internal sealed class DecomposedPermissionSetState
{
    public MetadataType? PermissionSetType { get; set; }

    public OrderedDictionary<string, List<XElement>> ParentToChildren { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Mutable transaction state shared across transformers during a single <see cref="MetadataConverter"/> run.
/// </summary>
public sealed class ConvertContext
{
    internal OrderedDictionary<string, RecompositionEntry> Recomposition { get; } = new(StringComparer.Ordinal);

    internal NonDecompositionState NonDecomposition { get; } = new();

    internal DecomposedLabelsState DecomposedLabels { get; } = new();

    internal DecomposedPermissionSetState DecomposedPermissionSet { get; } = new();

    internal OrderedDictionary<string, ProfileMetadataEntry> ProfileMetadata { get; } = new(StringComparer.Ordinal);

    internal OrderedDictionary<string, ProfileSourceMergeEntry> ProfileSourceMerge { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, XElement> ParentXmlCache { get; } = new(StringComparer.Ordinal);
}
