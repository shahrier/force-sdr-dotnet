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

    public const string DecomposeCustomLabelsPresetResourceName =
        "ForceSdr.Registry.Data.Presets.decomposeCustomLabels.json";

    public const string DecomposePermissionSetPresetResourceName =
        "ForceSdr.Registry.Data.Presets.decomposePermissionSet.json";

    public static Stream OpenMetadataRegistryStream() =>
        OpenRequiredResource(MetadataRegistryResourceName);

    public static Stream OpenStandardValueSetRegistryStream() =>
        OpenRequiredResource(StandardValueSetRegistryResourceName);

    public static Stream OpenDecomposeCustomLabelsPresetStream() =>
        OpenRequiredResource(DecomposeCustomLabelsPresetResourceName);

    public static Stream OpenDecomposePermissionSetPresetStream() =>
        OpenRequiredResource(DecomposePermissionSetPresetResourceName);

    private static Stream OpenRequiredResource(string resourceName)
    {
        return typeof(EmbeddedRegistryData).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded registry resource '{resourceName}' was not found in assembly '{typeof(EmbeddedRegistryData).Assembly.FullName}'.");
    }
}
