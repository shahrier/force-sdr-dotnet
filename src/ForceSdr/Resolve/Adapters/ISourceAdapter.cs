namespace ForceSdr.Resolve.Adapters;

/// <summary>
/// Strategy interface for constructing <see cref="SourceComponent"/> instances for a metadata type.
/// </summary>
public interface ISourceAdapter
{
    bool AllowMetadataWithContent { get; }

    SourceComponent? GetComponent(string path, bool isResolvingSource = true);
}
