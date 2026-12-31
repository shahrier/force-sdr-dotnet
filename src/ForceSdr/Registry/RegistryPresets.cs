using System.Text.Json;

namespace ForceSdr.Registry;

/// <summary>
/// Loads and merges upstream GA <c>sourceBehaviorOptions</c> decomposition presets
/// (<c>decomposeCustomLabels</c>, <c>decomposePermissionSet</c>, and their <c>Beta2</c> aliases).
/// Mirrors <c>variants.ts</c> and <c>presetMap.ts</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public static class RegistryPresets
{
    public const string DecomposeCustomLabels = "decomposeCustomLabels";
    public const string DecomposeCustomLabelsBeta2 = "decomposeCustomLabelsBeta2";
    public const string DecomposePermissionSet = "decomposePermissionSet";
    public const string DecomposePermissionSetBeta2 = "decomposePermissionSetBeta2";

    private static readonly Dictionary<string, string> CanonicalPresetNames = new(StringComparer.Ordinal)
    {
        [DecomposeCustomLabels] = DecomposeCustomLabels,
        [DecomposeCustomLabelsBeta2] = DecomposeCustomLabels,
        [DecomposePermissionSet] = DecomposePermissionSet,
        [DecomposePermissionSetBeta2] = DecomposePermissionSet
    };

    public static IReadOnlyList<string> SupportedPresetNames { get; } =
    [
        DecomposeCustomLabels,
        DecomposeCustomLabelsBeta2,
        DecomposePermissionSet,
        DecomposePermissionSetBeta2
    ];

    public static MetadataRegistry GetEffectiveRegistry(
        MetadataRegistry baseRegistry,
        IEnumerable<string>? presetNames = null,
        string? projectDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(baseRegistry);

        IReadOnlyList<string> resolvedNames = presetNames is not null
            ? presetNames.ToList()
            : ReadProjectPresets(projectDirectory);

        if (resolvedNames.Count == 0)
        {
            return baseRegistry;
        }

        var types = new Dictionary<string, MetadataType>(baseRegistry.Types, StringComparer.Ordinal);
        var childTypes = new Dictionary<string, string>(baseRegistry.ChildTypes, StringComparer.Ordinal);
        var suffixes = new Dictionary<string, string>(baseRegistry.Suffixes, StringComparer.Ordinal);
        var strictDirs = new Dictionary<string, string>(baseRegistry.StrictDirectoryNames, StringComparer.Ordinal);

        var appliedCanonical = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawName in resolvedNames)
        {
            if (!CanonicalPresetNames.TryGetValue(rawName, out string? canonical))
            {
                throw new ArgumentException(
                    $"Failed to load preset \"{rawName}\". Currently available presets are: [{string.Join(", ", SupportedPresetNames)}].",
                    nameof(presetNames));
            }

            if (!appliedCanonical.Add(canonical))
            {
                continue;
            }

            RegistryPresetPatch patch = LoadPresetPatch(canonical);
            if (patch.Types is not null)
            {
                foreach ((string key, MetadataType value) in patch.Types)
                {
                    types[key] = value;
                }
            }

            if (patch.ChildTypes is not null)
            {
                foreach ((string key, string value) in patch.ChildTypes)
                {
                    childTypes[key] = value;
                }
            }

            if (patch.Suffixes is not null)
            {
                foreach ((string key, string value) in patch.Suffixes)
                {
                    suffixes[key] = value;
                }
            }

            if (patch.StrictDirectoryNames is not null)
            {
                foreach ((string key, string value) in patch.StrictDirectoryNames)
                {
                    strictDirs[key] = value;
                }
            }
        }

        RemoveEmptyValues(childTypes);
        RemoveEmptyValues(suffixes);
        RemoveEmptyValues(strictDirs);

        return new MetadataRegistry
        {
            Types = types,
            ChildTypes = childTypes,
            Suffixes = suffixes,
            StrictDirectoryNames = strictDirs
        };
    }

    public static IReadOnlyList<string> ReadProjectPresets(string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
        {
            return [];
        }

        string? current = Path.GetFullPath(startDirectory);
        while (!string.IsNullOrEmpty(current))
        {
            string candidate = Path.Combine(current, "sfdx-project.json");
            if (File.Exists(candidate))
            {
                return ParsePresetsFromProjectJson(candidate);
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }

        return [];
    }

    private static List<string> ParsePresetsFromProjectJson(string projectJsonPath)
    {
        using FileStream stream = File.OpenRead(projectJsonPath);
        using JsonDocument doc = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        AppendStringArray(doc.RootElement, "registryPresets", result, seen);
        AppendStringArray(doc.RootElement, "sourceBehaviorOptions", result, seen);
        return result;
    }

    private static void AppendStringArray(JsonElement root, string propertyName, List<string> target, HashSet<string> seen)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? value = item.GetString();
                if (!string.IsNullOrEmpty(value) && seen.Add(value))
                {
                    target.Add(value);
                }
            }
        }
    }

    private static RegistryPresetPatch LoadPresetPatch(string canonicalName)
    {
        using Stream stream = canonicalName switch
        {
            DecomposeCustomLabels => EmbeddedRegistryData.OpenDecomposeCustomLabelsPresetStream(),
            DecomposePermissionSet => EmbeddedRegistryData.OpenDecomposePermissionSetPresetStream(),
            _ => throw new ArgumentException($"Unsupported canonical preset '{canonicalName}'.", nameof(canonicalName))
        };

        return JsonSerializer.Deserialize(stream, RegistryJsonContext.Default.RegistryPresetPatch)
            ?? throw new InvalidOperationException($"Failed to deserialize preset '{canonicalName}'.");
    }

    private static void RemoveEmptyValues(Dictionary<string, string> map)
    {
        List<string>? toRemove = null;
        foreach ((string key, string value) in map)
        {
            if (value.Length == 0)
            {
                (toRemove ??= []).Add(key);
            }
        }

        if (toRemove is null)
        {
            return;
        }

        foreach (string key in toRemove)
        {
            map.Remove(key);
        }
    }
}
