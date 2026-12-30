namespace ForceSdr.Registry;

/// <summary>
/// Thrown when a requested metadata type or child metadata type definition cannot be found in the registry.
/// Mirrors <c>SfError</c> with name <c>RegistryError</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class MissingMetadataTypeException : Exception
{
    public MissingMetadataTypeException(string typeName)
        : base($"Missing metadata type definition in registry for id '{typeName}'.")
    {
        TypeName = typeName;
    }

    public MissingMetadataTypeException(string typeName, string message)
        : base(message)
    {
        TypeName = typeName;
    }

    public MissingMetadataTypeException(string parentTypeId, string childTypeId, string message)
        : base(message)
    {
        TypeName = childTypeId;
        ParentTypeId = parentTypeId;
    }

    public string TypeName { get; }

    public string? ParentTypeId { get; }
}
