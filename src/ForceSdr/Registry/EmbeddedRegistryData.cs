namespace ForceSdr.Registry;

/// <summary>
/// Provides access to the upstream Salesforce metadata registry JSON files embedded in this assembly.
/// </summary>
public static class EmbeddedRegistryData
{
    public const string UpstreamSdrVersion = "13.18.0";

    public const string MetadataRegistryResourceName =
        "ForceSdr.Registry.Data.metadataRegistry.json";

    public const string StandardValueSetRegistryResourceName =
        "ForceSdr.Registry.Data.stdValueSetRegistry.json";

    public static Stream OpenMetadataRegistryStream() =>
        OpenRequiredResource(MetadataRegistryResourceName);

    public static Stream OpenStandardValueSetRegistryStream() =>
        OpenRequiredResource(StandardValueSetRegistryResourceName);

    private static Stream OpenRequiredResource(string resourceName)
    {
        return typeof(EmbeddedRegistryData).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded registry resource '{resourceName}' was not found in assembly '{typeof(EmbeddedRegistryData).Assembly.FullName}'.");
    }
}
