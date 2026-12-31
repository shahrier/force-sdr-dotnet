using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace ForceSdr.Registry;

/// <summary>
/// Provides typed lookup operations over a <see cref="MetadataRegistry"/> and <see cref="StandardValueSetRegistry"/>.
/// Mirrors <c>RegistryAccess</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class RegistryAccess
{
    private static readonly Lazy<MetadataRegistry> DefaultRegistry = new(LoadDefaultRegistry);
    private static readonly Lazy<StandardValueSetRegistry> DefaultStandardValueSets = new(LoadDefaultStandardValueSets);

    private IReadOnlyList<MetadataType>? _strictFolderTypes;
    private IReadOnlyList<MetadataType>? _folderContentTypes;
    private IReadOnlyList<MetadataType>? _aliasTypes;
    private IReadOnlyList<MetadataType>? _enrichmentTypes;

    /// <summary>
    /// Initializes a new <see cref="RegistryAccess"/> backed by the embedded default metadata registry.
    /// </summary>
    public RegistryAccess()
        : this(DefaultRegistry.Value, DefaultStandardValueSets.Value)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="RegistryAccess"/> backed by the provided <paramref name="customRegistry"/>.
    /// Mirrors upstream <c>new RegistryAccess(registry)</c>, which replaces rather than merges with the default registry.
    /// </summary>
    public RegistryAccess(MetadataRegistry customRegistry)
        : this(customRegistry, DefaultStandardValueSets.Value)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="RegistryAccess"/> backed by custom metadata and standard value set registries.
    /// </summary>
    public RegistryAccess(MetadataRegistry customRegistry, StandardValueSetRegistry standardValueSets)
    {
        ArgumentNullException.ThrowIfNull(customRegistry);
        ArgumentNullException.ThrowIfNull(standardValueSets);

        Registry = customRegistry;
        StandardValueSets = standardValueSets;
    }

    public MetadataRegistry Registry { get; }

    public StandardValueSetRegistry StandardValueSets { get; }

    /// <summary>
    /// Creates a <see cref="RegistryAccess"/> with the specified GA <c>sourceBehaviorOptions</c> presets applied
    /// over the embedded default registry.
    /// </summary>
    public static RegistryAccess WithPresets(params string[] presetNames) =>
        new(
            RegistryPresets.GetEffectiveRegistry(DefaultRegistry.Value, presetNames),
            DefaultStandardValueSets.Value);

    /// <summary>
    /// Creates a <see cref="RegistryAccess"/> loading any <c>sourceBehaviorOptions</c> presets declared in the
    /// nearest ancestor <c>sfdx-project.json</c>.
    /// </summary>
    public static RegistryAccess FromProjectDirectory(string projectDirectory) =>
        new(
            RegistryPresets.GetEffectiveRegistry(DefaultRegistry.Value, presetNames: null, projectDirectory),
            DefaultStandardValueSets.Value);

    /// <summary>
    /// Queries a metadata type by its case-insensitive name or ID, resolving child types and aliases.
    /// Throws <see cref="MissingMetadataTypeException"/> if the type is not defined.
    /// </summary>
    public MetadataType GetTypeByName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        string lower = NormalizeKey(name);

        if (Registry.ChildTypes.TryGetValue(lower, out string? parentTypeId))
        {
            if (Registry.Types.TryGetValue(parentTypeId, out MetadataType? parentType)
                && parentType.Children?.Types.TryGetValue(lower, out MetadataType? childType) == true)
            {
                return childType;
            }

            throw new MissingMetadataTypeException(
                parentTypeId,
                lower,
                $"Type {parentTypeId} does not have a child type definition {lower}.");
        }

        if (!Registry.Types.TryGetValue(lower, out MetadataType? metadataType))
        {
            throw new MissingMetadataTypeException(name);
        }

        return ResolveAlias(metadataType);
    }

    /// <summary>
    /// Attempts to query a metadata type by its case-insensitive name or ID without throwing when missing.
    /// </summary>
    public bool TryGetTypeByName(string name, [NotNullWhen(true)] out MetadataType? metadataType)
    {
        ArgumentNullException.ThrowIfNull(name);

        string lower = NormalizeKey(name);

        if (Registry.ChildTypes.TryGetValue(lower, out string? parentTypeId))
        {
            if (Registry.Types.TryGetValue(parentTypeId, out MetadataType? parentType)
                && parentType.Children?.Types.TryGetValue(lower, out MetadataType? childType) == true)
            {
                metadataType = childType;
                return true;
            }

            metadataType = null;
            return false;
        }

        if (!Registry.Types.TryGetValue(lower, out MetadataType? found))
        {
            metadataType = null;
            return false;
        }

        metadataType = ResolveAlias(found);
        return true;
    }

    /// <summary>
    /// Queries a metadata type by its exact (case-sensitive) file suffix.
    /// Returns <see langword="null"/> if the suffix is not registered.
    /// </summary>
    public MetadataType? GetTypeBySuffix(string suffix)
    {
        ArgumentNullException.ThrowIfNull(suffix);

        if (Registry.Suffixes.TryGetValue(suffix, out string? typeId))
        {
            return GetTypeByName(typeId);
        }

        return null;
    }

    /// <summary>
    /// Searches top-level metadata types in registration order for the first type matching <paramref name="predicate"/>.
    /// If the matching type defines <see cref="MetadataType.AliasFor"/>, returns the target type instead.
    /// </summary>
    public MetadataType? FindType(Func<MetadataType, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        foreach (MetadataType type in Registry.Types.Values)
        {
            if (predicate(type))
            {
                return ResolveAlias(type);
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the metadata types that require a strict parent directory name.
    /// </summary>
    public IReadOnlyList<MetadataType> GetStrictFolderTypes()
    {
        IReadOnlyList<MetadataType>? cached = Volatile.Read(ref _strictFolderTypes);
        if (cached is null)
        {
            var list = new List<MetadataType>(Registry.StrictDirectoryNames.Count);
            foreach (string typeId in Registry.StrictDirectoryNames.Values)
            {
                list.Add(Registry.Types[typeId]);
            }

            cached = Interlocked.CompareExchange(ref _strictFolderTypes, list, null) ?? list;
        }

        return cached;
    }

    /// <summary>
    /// Returns top-level metadata types that define <see cref="MetadataType.FolderContentType"/> and are not aliases.
    /// </summary>
    public IReadOnlyList<MetadataType> GetFolderContentTypes()
    {
        IReadOnlyList<MetadataType>? cached = Volatile.Read(ref _folderContentTypes);
        if (cached is null)
        {
            var list = new List<MetadataType>();
            foreach (MetadataType type in Registry.Types.Values)
            {
                if (!string.IsNullOrEmpty(type.FolderContentType) && string.IsNullOrEmpty(type.AliasFor))
                {
                    list.Add(type);
                }
            }

            cached = Interlocked.CompareExchange(ref _folderContentTypes, list, null) ?? list;
        }

        return cached;
    }

    /// <summary>
    /// Returns top-level metadata types that define <see cref="MetadataType.AliasFor"/>.
    /// </summary>
    public IReadOnlyList<MetadataType> GetAliasTypes()
    {
        IReadOnlyList<MetadataType>? cached = Volatile.Read(ref _aliasTypes);
        if (cached is null)
        {
            var list = new List<MetadataType>();
            foreach (MetadataType type in Registry.Types.Values)
            {
                if (!string.IsNullOrEmpty(type.AliasFor))
                {
                    list.Add(type);
                }
            }

            cached = Interlocked.CompareExchange(ref _aliasTypes, list, null) ?? list;
        }

        return cached;
    }

    /// <summary>
    /// Returns top-level metadata types that define <see cref="MetadataType.Enrichment"/>.
    /// </summary>
    public IReadOnlyList<MetadataType> GetEnrichmentTypes()
    {
        IReadOnlyList<MetadataType>? cached = Volatile.Read(ref _enrichmentTypes);
        if (cached is null)
        {
            var list = new List<MetadataType>();
            foreach (MetadataType type in Registry.Types.Values)
            {
                if (type.Enrichment is not null)
                {
                    list.Add(type);
                }
            }

            cached = Interlocked.CompareExchange(ref _enrichmentTypes, list, null) ?? list;
        }

        return cached;
    }

    /// <summary>
    /// Finds the enrichment type registered for the given <paramref name="targetDirectory"/> and enrichment <paramref name="directory"/>.
    /// </summary>
    public MetadataType? GetEnrichmentType(string targetDirectory, string directory)
    {
        ArgumentNullException.ThrowIfNull(targetDirectory);
        ArgumentNullException.ThrowIfNull(directory);

        foreach (MetadataType type in GetEnrichmentTypes())
        {
            if (string.Equals(type.Enrichment?.TargetDirectory, targetDirectory, StringComparison.Ordinal)
                && string.Equals(type.Enrichment?.Directory, directory, StringComparison.Ordinal))
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the parent metadata type for the given child type name/ID, or <see langword="null"/> if none exists.
    /// </summary>
    public MetadataType? GetParentType(string childName)
    {
        ArgumentNullException.ThrowIfNull(childName);

        string lower = NormalizeKey(childName);
        if (Registry.ChildTypes.TryGetValue(lower, out string? parentTypeId))
        {
            return Registry.Types[parentTypeId];
        }

        return null;
    }

    private static string NormalizeKey(string value) =>
        value.ToLowerInvariant().Trim();

    private MetadataType ResolveAlias(MetadataType type) =>
        !string.IsNullOrEmpty(type.AliasFor) ? Registry.Types[type.AliasFor] : type;

    private static MetadataRegistry LoadDefaultRegistry()
    {
        using Stream stream = EmbeddedRegistryData.OpenMetadataRegistryStream();
        return JsonSerializer.Deserialize(stream, RegistryJsonContext.Default.MetadataRegistry)
            ?? throw new InvalidOperationException("Failed to deserialize embedded metadataRegistry.json.");
    }

    private static StandardValueSetRegistry LoadDefaultStandardValueSets()
    {
        using Stream stream = EmbeddedRegistryData.OpenStandardValueSetRegistryStream();
        return JsonSerializer.Deserialize(stream, RegistryJsonContext.Default.StandardValueSetRegistry)
            ?? throw new InvalidOperationException("Failed to deserialize embedded stdValueSetRegistry.json.");
    }
}
