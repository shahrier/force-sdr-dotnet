namespace ForceSdr.Convert;

/// <summary>
/// Thrown when converting metadata components between Source and Metadata API formats fails.
/// </summary>
public sealed class ConversionException : Exception
{
    public ConversionException(string message)
        : base(message)
    {
    }

    public ConversionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when a <c>UIBundle</c> component contains an invalid <c>ui-bundle.json</c> descriptor.
/// </summary>
public sealed class InvalidUiBundleConfigException : Exception
{
    public InvalidUiBundleConfigException(string message)
        : base(message)
    {
    }

    public InvalidUiBundleConfigException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
