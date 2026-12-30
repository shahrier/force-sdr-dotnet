namespace ForceSdr.Resolve;

/// <summary>
/// Thrown when a metadata type cannot be inferred from a path, a path does not exist,
/// or an unexpected child component is found inside a decomposed parent folder.
/// Mirrors <c>SfError</c> with name <c>TypeInferenceError</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class TypeInferenceException : Exception
{
    public TypeInferenceException(string path, string message)
        : base(message)
    {
        Path = path;
    }

    public string Path { get; }
}

/// <summary>
/// Thrown when a metadata component is missing required source or metadata files.
/// Mirrors <c>SfError</c> with name <c>ExpectedSourceFilesError</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class ExpectedSourceFilesException : Exception
{
    public ExpectedSourceFilesException(string path, string typeName)
        : base($"{path}: Expected source files for type '{typeName}'")
    {
        Path = path;
        TypeName = typeName;
    }

    public string Path { get; }

    public string TypeName { get; }
}

/// <summary>
/// Thrown when a required content or metadata XML file is excluded by <c>.forceignore</c>.
/// Mirrors <c>SfError</c> with name <c>UnexpectedForceIgnore</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class UnexpectedForceIgnoreException : Exception
{
    public UnexpectedForceIgnoreException(string ignoredPath, string requestedPath, string message)
        : base(message)
    {
        IgnoredPath = ignoredPath;
        RequestedPath = requestedPath;
    }

    public string IgnoredPath { get; }

    public string RequestedPath { get; }
}
