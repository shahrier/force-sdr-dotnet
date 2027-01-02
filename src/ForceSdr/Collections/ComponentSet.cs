using System.Collections;
using System.Xml;
using System.Xml.Linq;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Collections;

/// <summary>
/// A collection of Salesforce metadata components with no duplicate <c>(type, fullName)</c> members.
/// Multiple <see cref="SourceComponent"/> instances can coexist under the same member key
/// (for example, split across multiple package directories).
/// Mirrors <c>ComponentSet</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class ComponentSet : IEnumerable<IMetadataComponent>
{
    public const string Wildcard = "*";
    public const string DefaultApiVersion = PackageManifest.DefaultApiVersion;

    private const char KeyDelimiter = '#';

    private readonly RegistryAccess _registry;
    private readonly DecodeableMap<DecodeableMap<SourceComponent>> _components = new();
    private readonly DecodeableMap<DecodeableMap<SourceComponent>> _manifestComponents = new();
    private readonly Dictionary<DestructiveChangesType, DecodeableMap<DecodeableMap<SourceComponent>>> _destructiveComponents = new()
    {
        [DestructiveChangesType.Pre] = new(),
        [DestructiveChangesType.Post] = new()
    };
    private readonly HashSet<string> _withoutManifestEntry = new(StringComparer.Ordinal);
    private HashSet<string> _forceIgnoredPaths = new(StringComparer.Ordinal);

    public ComponentSet(RegistryAccess? registry = null)
    {
        _registry = registry ?? new RegistryAccess();
    }

    public ComponentSet(IEnumerable<IMetadataComponent> components, RegistryAccess? registry = null)
        : this(registry)
    {
        ArgumentNullException.ThrowIfNull(components);

        foreach (IMetadataComponent component in components)
        {
            DestructiveChangesType? destructiveType = component is SourceComponent sc
                ? sc.DestructiveChangesType
                : null;
            Add(component, destructiveType);
        }
    }

    public ComponentSet(IEnumerable<MetadataMember> members, RegistryAccess? registry = null)
        : this(registry)
    {
        ArgumentNullException.ThrowIfNull(members);

        foreach (MetadataMember member in members)
        {
            Add(member);
        }
    }

    /// <summary>
    /// Metadata API version to use for API operations (e.g. <c>"68.0"</c>).
    /// </summary>
    public string? ApiVersion { get; set; }

    /// <summary>
    /// Source metadata API version emitted in generated manifests (takes precedence over <see cref="ApiVersion"/>).
    /// </summary>
    public string? SourceApiVersion { get; set; }

    /// <summary>
    /// Optional package <c>&lt;fullName&gt;</c> value for managed/unmanaged packages.
    /// </summary>
    public string? FullName { get; set; }

    /// <summary>
    /// When <see langword="true"/>, empty decomposed parent objects (e.g. <c>&lt;CustomObject/&gt;</c>) are retained in generated manifests.
    /// </summary>
    public bool ForRetrieve { get; set; }

    /// <summary>
    /// Gets or sets the default destructive changes phase (defaults to <see cref="Collections.DestructiveChangesType.Post"/>).
    /// </summary>
    public DestructiveChangesType DestructiveChangesType { get; set; } = DestructiveChangesType.Post;

    public IReadOnlySet<string> ForceIgnoredPaths => _forceIgnoredPaths;

    /// <summary>
    /// Counts each <see cref="SourceComponent"/> individually; manifest-only members count as 1 each.
    /// </summary>
    public int Count
    {
        get
        {
            int size = 0;
            foreach (DecodeableMap<SourceComponent> collection in _components.Values)
            {
                size += collection.Count == 0 ? 1 : collection.Count;
            }

            return size;
        }
    }

    public static ComponentSet FromSource(string fsPath)
    {
        ArgumentNullException.ThrowIfNull(fsPath);
        return FromSource(new FromSourceOptions { FsPaths = [fsPath] });
    }

    public static ComponentSet FromSource(IEnumerable<string> fsPaths)
    {
        ArgumentNullException.ThrowIfNull(fsPaths);
        return FromSource(new FromSourceOptions { FsPaths = [.. fsPaths] });
    }

    public static ComponentSet FromSource(FromSourceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        RegistryAccess registry = options.Registry ?? new RegistryAccess();
        MetadataResolver resolver = options.ForceIgnore is not null
            ? new MetadataResolver(registry, options.Tree, options.ForceIgnore)
            : new MetadataResolver(registry, options.Tree, options.UseFsForceIgnore);

        var set = new ComponentSet(registry);
        Func<SourceComponent, bool>? filter = options.Include is not null ? options.Include.Has : null;

        foreach (string path in options.FsPaths)
        {
            foreach (SourceComponent component in resolver.GetComponentsFromPath(path, filter))
            {
                set.Add(component);
            }
        }

        if (options.FsDeletePaths is not null)
        {
            foreach (string path in options.FsDeletePaths)
            {
                foreach (SourceComponent component in resolver.GetComponentsFromPath(path, filter))
                {
                    set.Add(component, DestructiveChangesType.Post);
                }
            }
        }

        set._forceIgnoredPaths = new HashSet<string>(resolver.ForceIgnoredPaths, StringComparer.Ordinal);
        return set;
    }

    public static ComponentSet FromManifest(string manifestPath)
    {
        ArgumentNullException.ThrowIfNull(manifestPath);
        return FromManifest(new FromManifestOptions { ManifestPath = manifestPath });
    }

    public static Task<ComponentSet> FromManifestAsync(string manifestPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifestPath);
        return FromManifestAsync(new FromManifestOptions { ManifestPath = manifestPath }, cancellationToken);
    }

    public static ComponentSet FromManifest(FromManifestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        RegistryAccess registry = options.Registry ?? new RegistryAccess();
        var manifestResolver = new ManifestResolver(options.Tree, registry);
        ResolvedManifest manifest = manifestResolver.Resolve(options.ManifestPath);

        ResolvedManifest? pre = !string.IsNullOrEmpty(options.DestructivePre)
            ? manifestResolver.Resolve(options.DestructivePre)
            : null;
        ResolvedManifest? post = !string.IsNullOrEmpty(options.DestructivePost)
            ? manifestResolver.Resolve(options.DestructivePost)
            : null;

        return BuildFromResolvedManifest(manifest, pre, post, options, registry);
    }

    public static async Task<ComponentSet> FromManifestAsync(
        FromManifestOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        RegistryAccess registry = options.Registry ?? new RegistryAccess();
        var manifestResolver = new ManifestResolver(options.Tree, registry);
        ResolvedManifest manifest = await manifestResolver.ResolveAsync(options.ManifestPath, cancellationToken)
            .ConfigureAwait(false);

        ResolvedManifest? pre = !string.IsNullOrEmpty(options.DestructivePre)
            ? await manifestResolver.ResolveAsync(options.DestructivePre, cancellationToken).ConfigureAwait(false)
            : null;
        ResolvedManifest? post = !string.IsNullOrEmpty(options.DestructivePost)
            ? await manifestResolver.ResolveAsync(options.DestructivePost, cancellationToken).ConfigureAwait(false)
            : null;

        return BuildFromResolvedManifest(manifest, pre, post, options, registry);
    }

    public void Add(IMetadataComponent component, DestructiveChangesType? deletionType = null)
    {
        ArgumentNullException.ThrowIfNull(component);

        string key = SimpleKey(component);
        _withoutManifestEntry.Remove(key);

        if (!_components.ContainsKey(key))
        {
            _components[key] = new DecodeableMap<SourceComponent>();
        }

        if (component is not SourceComponent sourceComponent)
        {
            if (deletionType is null)
            {
                var stub = new SourceComponent(component.FullName, component.Type);
                string stubKey = SourceKey(stub);
                if (!_manifestComponents.ContainsKey(key))
                {
                    _manifestComponents[key] = new DecodeableMap<SourceComponent>();
                }

                _manifestComponents[key][stubKey] = stub;
            }

            return;
        }

        string srcKey = SourceKey(sourceComponent);
        _components[key][srcKey] = sourceComponent;

        if (deletionType is { } phase)
        {
            RemoveFromManifestMap(key, srcKey);
            RemoveFromDestructiveMaps(key, srcKey);
            sourceComponent.SetMarkedForDelete(phase);
            DecodeableMap<DecodeableMap<SourceComponent>> phaseMap = _destructiveComponents[phase];
            if (!phaseMap.ContainsKey(key))
            {
                phaseMap[key] = new DecodeableMap<SourceComponent>();
            }

            phaseMap[key][srcKey] = sourceComponent;
            _components[key][srcKey] = sourceComponent;
        }
        else
        {
            RemoveFromDestructiveMaps(key, srcKey);
            sourceComponent.SetMarkedForDelete(null);
            if (!_manifestComponents.ContainsKey(key))
            {
                _manifestComponents[key] = new DecodeableMap<SourceComponent>();
            }

            _manifestComponents[key][srcKey] = sourceComponent;
        }
    }

    public void Add(MetadataMember member, DestructiveChangesType? deletionType = null)
    {
        ArgumentNullException.ThrowIfNull(member);

        MetadataType type = _registry.GetTypeByName(member.TypeName);
        if (deletionType is { } phase)
        {
            Add(new SourceComponent(member.FullName, type), phase);
        }
        else
        {
            Add(new MetadataComponent(member.FullName, type));
        }
    }

    public void AddWithoutManifestEntry(SourceComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);

        Add(component);
        _withoutManifestEntry.Add(SimpleKey(component));
    }

    public bool IsWithoutManifestEntry(IMetadataComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        return _withoutManifestEntry.Contains(SimpleKey(component));
    }

    public bool Has(IMetadataComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);

        if (_components.ContainsKey(SimpleKey(component)))
        {
            return true;
        }

        if (_components.ContainsKey(SimpleKey(component.Type.Id, Wildcard)))
        {
            return true;
        }

        if (component is SourceComponent { Parent: { } parent })
        {
            if (_components.ContainsKey(SimpleKey(parent)))
            {
                return true;
            }

            if (_components.ContainsKey(SimpleKey(parent.Type.Id, Wildcard)))
            {
                return true;
            }

            if (_components.ContainsKey(SimpleKey(component.Type.Id, $"{parent.FullName}.{Wildcard}")))
            {
                return true;
            }
        }

        return false;
    }

    public bool Has(MetadataMember member)
    {
        ArgumentNullException.ThrowIfNull(member);

        string typeKey = NormalizeTypeKey(member.TypeName);
        return _components.ContainsKey(SimpleKey(typeKey, member.FullName))
            || _components.ContainsKey(SimpleKey(typeKey, Wildcard));
    }

    public IReadOnlyList<SourceComponent> GetSourceComponents()
    {
        var results = new List<SourceComponent>();
        foreach (IMetadataComponent component in this)
        {
            if (component is SourceComponent sourceComponent)
            {
                results.Add(sourceComponent);
            }
        }

        return results;
    }

    public IReadOnlyList<SourceComponent> GetSourceComponents(IMetadataComponent member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return GetSourceComponentsByKey(SimpleKey(member));
    }

    public IReadOnlyList<SourceComponent> GetSourceComponents(MetadataMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return GetSourceComponentsByKey(SimpleKey(NormalizeTypeKey(member.TypeName), member.FullName));
    }

    public IReadOnlyList<string> GetComponentFilenames(MetadataMember member)
    {
        ArgumentNullException.ThrowIfNull(member);

        string typeKey = NormalizeTypeKey(member.TypeName);
        string key = SimpleKey(typeKey, member.FullName);
        if (_components.TryGetValue(key, out DecodeableMap<SourceComponent>? componentMap))
        {
            return CollectFilenames(componentMap.Values);
        }

        MetadataType? parentType = _registry.GetParentType(member.TypeName);
        int dotIndex = member.FullName.LastIndexOf('.');
        if (parentType is not null && dotIndex > 0)
        {
            string parentFullName = member.FullName[..dotIndex];
            string parentKey = SimpleKey(parentType.Id, parentFullName);
            if (_components.TryGetValue(parentKey, out DecodeableMap<SourceComponent>? parentMap))
            {
                var matchingChildren = new List<SourceComponent>();
                foreach (SourceComponent parent in parentMap.Values)
                {
                    foreach (SourceComponent child in parent.GetChildren())
                    {
                        if (string.Equals(child.FullName, member.FullName, StringComparison.Ordinal))
                        {
                            matchingChildren.Add(child);
                        }
                    }
                }

                return CollectFilenames(matchingChildren);
            }
        }

        return [];
    }

    public IReadOnlyList<DestructiveChangesType> GetTypesOfDestructiveChanges()
    {
        var phases = new List<DestructiveChangesType>(2);
        if (_destructiveComponents[DestructiveChangesType.Pre].Count > 0)
        {
            phases.Add(DestructiveChangesType.Pre);
        }

        if (_destructiveComponents[DestructiveChangesType.Post].Count > 0)
        {
            phases.Add(DestructiveChangesType.Post);
        }

        return phases;
    }

    /// <summary>
    /// Resolves the API version to emit in manifests:
    /// <see cref="SourceApiVersion"/> ?? <see cref="ApiVersion"/> ?? <see cref="DefaultApiVersion"/> (<c>"68.0"</c>).
    /// If the set contains a <c>ComputeApp</c> component, enforces a minimum version of <c>68.0</c>.
    /// </summary>
    public string ResolveApiVersion()
    {
        string version = !string.IsNullOrEmpty(SourceApiVersion)
            ? SourceApiVersion
            : (!string.IsNullOrEmpty(ApiVersion) ? ApiVersion : DefaultApiVersion);

        bool hasComputeApp = this.Any(c => string.Equals(c.Type.Name, "ComputeApp", StringComparison.Ordinal));
        if (hasComputeApp && double.TryParse(version, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double numeric) && numeric < 68.0)
        {
            return "68.0";
        }

        return version;
    }

    public PackageManifest GetManifestObject(DestructiveChangesType? destructiveType = null)
    {
        bool hasDestructive = GetTypesOfDestructiveChanges().Count > 0;
        DecodeableMap<DecodeableMap<SourceComponent>> sourceMap = hasDestructive
            ? (destructiveType is { } phase ? _destructiveComponents[phase] : _manifestComponents)
            : _components;

        var typeMap = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach ((string key, DecodeableMap<SourceComponent> cmpMap) in sourceMap)
        {
            if (_withoutManifestEntry.Contains(key))
            {
                continue;
            }

            (string typeId, string fullName) = SplitOnFirstDelimiter(key);
            MetadataType type = _registry.GetTypeByName(typeId);

            foreach (SourceComponent comp in cmpMap.Values)
            {
                foreach (SourceComponent child in comp.GetChildren())
                {
                    AddToTypeMap(typeMap, child.Type, child.FullName, destructiveType);
                }
            }

            if (!ForRetrieve && ShouldSkipEmptyDecomposedParent(type, fullName, cmpMap))
            {
                continue;
            }

            MetadataType manifestType = !string.IsNullOrEmpty(type.FolderContentType)
                ? _registry.GetTypeByName(type.FolderContentType)
                : type;
            string manifestFullName = ConstructFullName(_registry, type, fullName);
            AddToTypeMap(typeMap, manifestType, manifestFullName, destructiveType);
        }

        List<PackageTypeMembers> typeMembers = typeMap
            .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
            .Select(kvp => new PackageTypeMembers(
                kvp.Key,
                kvp.Value.OrderBy(m => m, StringComparer.Ordinal).ToArray()))
            .ToList();

        return new PackageManifest(typeMembers, ResolveApiVersion(), FullName);
    }

    public string GetPackageXml(int indentation = 4, DestructiveChangesType? destructiveType = null) =>
        GetManifestObject(destructiveType).ToXml(indentation);

    public IEnumerator<IMetadataComponent> GetEnumerator()
    {
        foreach ((string key, DecodeableMap<SourceComponent> sourceComponents) in _components)
        {
            if (sourceComponents.Count == 0)
            {
                (string typeId, string fullName) = SplitOnFirstDelimiter(key);
                yield return new MetadataComponent(fullName, _registry.GetTypeByName(typeId));
            }
            else
            {
                foreach (SourceComponent component in sourceComponents.Values)
                {
                    yield return component;
                }
            }
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public static string SimpleKey(IMetadataComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        return SimpleKey(component.Type.Id, component.FullName);
    }

    private static string SimpleKey(string typeId, string fullName) =>
        $"{typeId}{KeyDelimiter}{fullName}";

    private static string NormalizeTypeKey(string typeName) =>
        typeName.ToLowerInvariant().Trim();

    private static string SourceKey(SourceComponent component) =>
        $"{component.Type.Name}{component.FullName}{component.Xml ?? string.Empty}{component.Content ?? string.Empty}";

    private static (string TypeId, string FullName) SplitOnFirstDelimiter(string key)
    {
        int index = key.IndexOf(KeyDelimiter);
        return (key[..index], key[(index + 1)..]);
    }

    private IReadOnlyList<SourceComponent> GetSourceComponentsByKey(string key)
    {
        if (!_components.TryGetValue(key, out DecodeableMap<SourceComponent>? collection) || collection.Count == 0)
        {
            return [];
        }

        return [.. collection.Values];
    }

    private void RemoveFromManifestMap(string key, string sourceKey)
    {
        if (_manifestComponents.TryGetValue(key, out DecodeableMap<SourceComponent>? components)
            && components.Remove(sourceKey)
            && components.Count == 0)
        {
            _manifestComponents.Remove(key);
        }
    }

    private void RemoveFromDestructiveMaps(string key, string sourceKey)
    {
        foreach (DecodeableMap<DecodeableMap<SourceComponent>> phaseMap in _destructiveComponents.Values)
        {
            if (!phaseMap.TryGetValue(key, out DecodeableMap<SourceComponent>? components)
                || !components.Remove(sourceKey))
            {
                continue;
            }

            if (components.Count == 0)
            {
                phaseMap.Remove(key);
            }
        }
    }

    private static ComponentSet BuildFromResolvedManifest(
        ResolvedManifest manifest,
        ResolvedManifest? pre,
        ResolvedManifest? post,
        FromManifestOptions options,
        RegistryAccess registry)
    {
        bool resolveSource = options.ResolveSourcePaths is not null;
        ComponentSet? resolveIncludeSet = resolveSource ? new ComponentSet(registry) : null;
        ComponentSet? resolvePreSet = resolveSource ? new ComponentSet(registry) : null;
        ComponentSet? resolvePostSet = resolveSource ? new ComponentSet(registry) : null;

        var result = new ComponentSet(registry)
        {
            SourceApiVersion = manifest.ApiVersion,
            FullName = manifest.FullName
        };

        void AddComponent(IMetadataComponent component, DestructiveChangesType? deletionType = null)
        {
            if (deletionType is null)
            {
                resolveIncludeSet?.Add(component);
            }
            else if (deletionType == DestructiveChangesType.Pre)
            {
                resolvePreSet?.Add(component, DestructiveChangesType.Pre);
            }
            else
            {
                resolvePostSet?.Add(component, DestructiveChangesType.Post);
            }

            bool isWildcard = component.FullName == Wildcard;
            if (!resolveSource || !isWildcard || options.ForceAddWildcards)
            {
                result.Add(component, deletionType);
            }
        }

        if (pre is not null)
        {
            foreach (MetadataComponent comp in pre.Components)
            {
                AddComponent(new SourceComponent(comp.FullName, comp.Type), DestructiveChangesType.Pre);
            }
        }

        if (post is not null)
        {
            foreach (MetadataComponent comp in post.Components)
            {
                AddComponent(new SourceComponent(comp.FullName, comp.Type), DestructiveChangesType.Post);
            }
        }

        foreach (MetadataComponent comp in manifest.Components)
        {
            AddComponent(comp);
        }

        if (options.ResolveSourcePaths is { Count: > 0 } sourcePaths)
        {
            ComponentSet resolved = FromSource(new FromSourceOptions
            {
                FsPaths = sourcePaths,
                Tree = options.Tree,
                Include = resolveIncludeSet,
                Registry = registry,
                UseFsForceIgnore = options.UseFsForceIgnore,
                ForceIgnore = options.ForceIgnore
            });

            result._forceIgnoredPaths = new HashSet<string>(resolved.ForceIgnoredPaths, StringComparer.Ordinal);
            foreach (IMetadataComponent component in resolved)
            {
                result.Add(component);
            }

            if (resolveIncludeSet?.Count == 0)
            {
                if (resolvePreSet?.Count > 0)
                {
                    ComponentSet preResolved = FromSource(new FromSourceOptions
                    {
                        FsPaths = sourcePaths,
                        Tree = options.Tree,
                        Include = resolvePreSet,
                        Registry = registry,
                        UseFsForceIgnore = options.UseFsForceIgnore,
                        ForceIgnore = options.ForceIgnore
                    });
                    foreach (IMetadataComponent component in preResolved)
                    {
                        result.Add(component, DestructiveChangesType.Pre);
                    }
                }

                if (resolvePostSet?.Count > 0)
                {
                    ComponentSet postResolved = FromSource(new FromSourceOptions
                    {
                        FsPaths = sourcePaths,
                        Tree = options.Tree,
                        Include = resolvePostSet,
                        Registry = registry,
                        UseFsForceIgnore = options.UseFsForceIgnore,
                        ForceIgnore = options.ForceIgnore
                    });
                    foreach (IMetadataComponent component in postResolved)
                    {
                        result.Add(component, DestructiveChangesType.Post);
                    }
                }
            }
        }

        return result;
    }

    private static bool ShouldSkipEmptyDecomposedParent(
        MetadataType type,
        string fullName,
        DecodeableMap<SourceComponent> cmpMap)
    {
        if (type.Strategies?.Transformer != "decomposed" || type.Children is null)
        {
            return false;
        }

        bool hasNonUnaddressable = type.Children.Types.Values.Any(t => t.UnaddressableWithoutParent != true);
        bool hasAddressable = type.Children.Types.Values.Any(t => t.IsAddressable != false);
        if (!hasNonUnaddressable || !hasAddressable)
        {
            return false;
        }

        SourceComponent? parentComp = cmpMap.Values.FirstOrDefault(c => string.Equals(c.FullName, fullName, StringComparison.Ordinal));
        if (string.IsNullOrEmpty(parentComp?.Xml))
        {
            return false;
        }

        return !ObjectHasSomeRealValues(parentComp);
    }

    private static bool ObjectHasSomeRealValues(SourceComponent component)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        using Stream stream = component.Tree.OpenRead(component.Xml!);
        using XmlReader reader = XmlReader.Create(stream, settings);
        XDocument doc = XDocument.Load(reader);
        XElement? root = doc.Root;
        if (root is null)
        {
            return false;
        }

        // An empty decomposed root like <CustomObject xmlns="..."/> has no child elements.
        return root.HasElements;
    }

    private static string ConstructFullName(RegistryAccess registry, MetadataType type, string fullName)
    {
        if (type.Name is "DashboardFolder" or "ReportFolder" or "EmailTemplateFolder" && !fullName.EndsWith('/'))
        {
            return $"{fullName}/";
        }

        MetadataType? parentType = registry.GetParentType(type.Name);
        if (parentType?.Strategies?.Recomposition == "startEmpty" && fullName.Contains('.', StringComparison.Ordinal))
        {
            string[] parts = fullName.Split('.');
            if (parts.Length >= 2)
            {
                return parts[1];
            }
        }

        return fullName;
    }

    private static void AddToTypeMap(
        Dictionary<string, HashSet<string>> typeMap,
        MetadataType type,
        string fullName,
        DestructiveChangesType? destructiveType)
    {
        if (type.IsAddressable == false || type.ExcludeFromManifest == true)
        {
            return;
        }

        if (fullName == Wildcard && type.SupportsWildcardAndName != true && destructiveType is null)
        {
            typeMap[type.Name] = new HashSet<string>(StringComparer.Ordinal) { fullName };
            return;
        }

        if (!typeMap.TryGetValue(type.Name, out HashSet<string>? existing))
        {
            existing = new HashSet<string>(StringComparer.Ordinal);
            typeMap[type.Name] = existing;
        }

        if (!existing.Contains(Wildcard) || type.SupportsWildcardAndName == true)
        {
            existing.Add(fullName);
        }
    }

    private static List<string> CollectFilenames(IEnumerable<SourceComponent> components)
    {
        var output = new HashSet<string>(StringComparer.Ordinal);
        foreach (SourceComponent component in components)
        {
            foreach (string path in component.WalkContent())
            {
                output.Add(path);
            }

            if (!string.IsNullOrEmpty(component.Content))
            {
                output.Add(component.Content);
            }

            if (!string.IsNullOrEmpty(component.Xml))
            {
                output.Add(component.Xml);
            }
        }

        return [.. output];
    }
}
