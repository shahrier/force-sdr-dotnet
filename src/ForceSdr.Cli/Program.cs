using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ForceSdr.Cli;
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

const string DefaultApiVersion = "68.0";

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

try
{
    return args[0] switch
    {
        "--version" or "version" => RunVersion(),
        "registry" => RunRegistry(args[1..]),
        "resolve" => RunResolve(args[1..]),
        "manifest" => RunManifest(args[1..]),
        _ => Fail($"Unknown command '{args[0]}'. Run 'force-sdr --help' for usage.", "UsageError", 2)
    };
}
catch (MissingMetadataTypeException ex)
{
    return Fail(ex.Message, nameof(MissingMetadataTypeException), 1);
}
catch (TypeInferenceException ex)
{
    return Fail(ex.Message, nameof(TypeInferenceException), 1);
}
catch (ExpectedSourceFilesException ex)
{
    return Fail(ex.Message, nameof(ExpectedSourceFilesException), 1);
}
catch (UnexpectedForceIgnoreException ex)
{
    return Fail(ex.Message, nameof(UnexpectedForceIgnoreException), 1);
}
catch (InvalidManifestException ex)
{
    return Fail(ex.Message, nameof(InvalidManifestException), 1);
}
catch (Exception ex)
{
    return Fail(ex.Message, ex.GetType().Name, 1);
}

static int RunVersion()
{
    WriteJson(
        new CliVersionDto("force-sdr", EmbeddedRegistryData.UpstreamSdrVersion, DefaultApiVersion),
        CliJsonContext.Default.CliVersionDto);
    return 0;
}

static int RunRegistry(string[] args)
{
    if (args.Length == 0)
    {
        return Fail("Expected registry subcommand: lookup, suffix, or standard-value-sets.", "UsageError", 2);
    }

    var access = new RegistryAccess();
    switch (args[0])
    {
        case "lookup":
            if (args.Length < 2)
            {
                return Fail("Usage: force-sdr registry lookup <name>", "UsageError", 2);
            }

            MetadataType found = access.GetTypeByName(args[1]);
            WriteJson(ToTypeDto(found), CliJsonContext.Default.CliMetadataTypeDto);
            return 0;

        case "suffix":
            if (args.Length < 2)
            {
                return Fail("Usage: force-sdr registry suffix <suffix>", "UsageError", 2);
            }

            MetadataType? bySuffix = access.GetTypeBySuffix(args[1]);
            if (bySuffix is null)
            {
                return Fail($"No metadata type registered for suffix '{args[1]}'.", "MissingSuffix", 1);
            }

            WriteJson(ToTypeDto(bySuffix), CliJsonContext.Default.CliMetadataTypeDto);
            return 0;

        case "standard-value-sets":
            IReadOnlyList<string> fullNames = access.StandardValueSets.FullNames;
            WriteJson(
                new CliStandardValueSetsDto(fullNames.Count, fullNames),
                CliJsonContext.Default.CliStandardValueSetsDto);
            return 0;

        default:
            return Fail($"Unknown registry subcommand '{args[0]}'.", "UsageError", 2);
    }
}

static int RunResolve(string[] args)
{
    if (args.Length == 0)
    {
        return Fail("Usage: force-sdr resolve <path> [--no-forceignore] [--expand-children] [--relative-to <baseDir>]", "UsageError", 2);
    }

    string? targetPath = null;
    bool useFsForceIgnore = true;
    bool expandChildren = false;
    string? relativeTo = null;

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--no-forceignore":
                useFsForceIgnore = false;
                break;

            case "--expand-children":
                expandChildren = true;
                break;

            case "--relative-to":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing directory argument after '--relative-to'.", "UsageError", 2);
                }

                relativeTo = Path.GetFullPath(args[++i]);
                break;

            default:
                if (targetPath is not null)
                {
                    return Fail($"Unexpected argument '{args[i]}'.", "UsageError", 2);
                }

                targetPath = args[i];
                break;
        }
    }

    if (string.IsNullOrEmpty(targetPath))
    {
        return Fail("Missing target path for 'resolve'.", "UsageError", 2);
    }

    string fullTarget = Path.GetFullPath(targetPath);
    string displayRoot = relativeTo is not null ? ToRelativePosix(relativeTo, fullTarget) : fullTarget;
    if (displayRoot.Length == 0)
    {
        displayRoot = ".";
    }

    var resolver = new MetadataResolver(useFsForceIgnore: useFsForceIgnore);
    IReadOnlyList<SourceComponent> resolved = resolver.GetComponentsFromPath(fullTarget);

    var dtos = new List<CliComponentDto>(resolved.Count);
    foreach (SourceComponent component in resolved)
    {
        if (expandChildren)
        {
            IReadOnlyList<SourceComponent> children = component.GetChildren();
            if (children.Count > 0)
            {
                foreach (SourceComponent child in children)
                {
                    dtos.Add(ToComponentDto(child, relativeTo, includeChildren: false));
                }

                continue;
            }
        }

        dtos.Add(ToComponentDto(component, relativeTo, includeChildren: true));
    }

    dtos.Sort(CompareComponents);

    WriteJson(
        new CliResolveResultDto(displayRoot, dtos.Count, dtos),
        CliJsonContext.Default.CliResolveResultDto);
    return 0;
}

static int RunManifest(string[] args)
{
    if (args.Length == 0)
    {
        return Fail("Expected manifest subcommand: generate or parse.", "UsageError", 2);
    }

    switch (args[0])
    {
        case "generate":
            return RunManifestGenerate(args[1..]);

        case "parse":
            return RunManifestParse(args[1..]);

        default:
            return Fail($"Unknown manifest subcommand '{args[0]}'.", "UsageError", 2);
    }
}

static int RunManifestGenerate(string[] args)
{
    string? targetPath = null;
    string apiVersion = PackageManifest.DefaultApiVersion;
    bool useFsForceIgnore = true;
    string? outputPath = null;
    var includeMembers = new List<MetadataMember>();

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--api-version":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing version after '--api-version'.", "UsageError", 2);
                }

                apiVersion = args[++i];
                break;

            case "--include":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing <Type:FullName> value after '--include'.", "UsageError", 2);
                }

                string spec = args[++i];
                int colon = spec.IndexOf(':');
                if (colon <= 0 || colon >= spec.Length - 1)
                {
                    return Fail($"Invalid --include value '{spec}'. Expected 'Type:FullName'.", "UsageError", 2);
                }

                includeMembers.Add(new MetadataMember(spec[(colon + 1)..], spec[..colon]));
                break;

            case "--no-forceignore":
                useFsForceIgnore = false;
                break;

            case "--output":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing file path after '--output'.", "UsageError", 2);
                }

                outputPath = args[++i];
                break;

            default:
                if (targetPath is not null)
                {
                    return Fail($"Unexpected argument '{args[i]}'.", "UsageError", 2);
                }

                targetPath = args[i];
                break;
        }
    }

    if (string.IsNullOrEmpty(targetPath))
    {
        return Fail("Usage: force-sdr manifest generate <path> [--api-version 68.0] [--include <Type:FullName>...] [--no-forceignore] [--output <file>]", "UsageError", 2);
    }

    var registry = new RegistryAccess();
    ComponentSet? includeSet = includeMembers.Count > 0 ? new ComponentSet(includeMembers, registry) : null;
    ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
    {
        FsPaths = [Path.GetFullPath(targetPath)],
        Registry = registry,
        Include = includeSet,
        UseFsForceIgnore = useFsForceIgnore
    });
    set.SourceApiVersion = apiVersion;

    string xml = set.GetPackageXml();
    if (!string.IsNullOrEmpty(outputPath))
    {
        string fullOut = Path.GetFullPath(outputPath);
        string? outDir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        File.WriteAllText(fullOut, xml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
    else
    {
        Console.Out.Write(xml);
    }

    return 0;
}

static int RunManifestParse(string[] args)
{
    if (args.Length < 1)
    {
        return Fail("Usage: force-sdr manifest parse <package.xml>", "UsageError", 2);
    }

    var resolver = new ManifestResolver();
    ResolvedManifest resolved = resolver.Resolve(Path.GetFullPath(args[0]));
    var items = resolved.Components
        .Select(c => new CliManifestMemberDto(c.Type.Id, c.Type.Name, c.FullName))
        .OrderBy(c => c.TypeId, StringComparer.Ordinal)
        .ThenBy(c => c.FullName, StringComparer.Ordinal)
        .ToList();

    WriteJson(
        new CliManifestParseResultDto(resolved.ApiVersion, resolved.FullName, items.Count, items),
        CliJsonContext.Default.CliManifestParseResultDto);
    return 0;
}

static CliMetadataTypeDto ToTypeDto(MetadataType t)
{
    string[] childIds = t.Children?.Types.Keys.Order(StringComparer.Ordinal).ToArray() ?? [];
    CliStrategiesDto? strategies = t.Strategies is null
        ? null
        : new CliStrategiesDto(
            t.Strategies.Adapter,
            t.Strategies.Transformer,
            t.Strategies.Decomposition,
            t.Strategies.Recomposition,
            t.Strategies.Transport);

    return new CliMetadataTypeDto(
        t.Id,
        t.Name,
        t.DirectoryName,
        t.Suffix,
        t.LegacySuffix,
        t.MetaFileSuffix,
        t.InFolder,
        t.StrictDirectoryName,
        t.IgnoreParsedFullName,
        t.IgnoreParentName,
        t.IsAddressable,
        t.FolderType,
        t.FolderContentType,
        t.AliasFor,
        strategies,
        childIds);
}

static CliComponentDto ToComponentDto(SourceComponent component, string? relativeTo, bool includeChildren)
{
    List<CliComponentDto> children = [];
    if (includeChildren)
    {
        foreach (SourceComponent child in component.GetChildren())
        {
            children.Add(ToComponentDto(child, relativeTo, includeChildren: false));
        }

        children.Sort(CompareComponents);
    }

    var walk = new List<string>();
    foreach (string file in component.WalkContent())
    {
        walk.Add(FormatPath(file, relativeTo)!);
    }

    walk.Sort(StringComparer.Ordinal);

    return new CliComponentDto(
        component.Type.Id,
        component.Type.Name,
        component.Name,
        component.FullName,
        component.IsAddressable,
        FormatPath(component.Xml, relativeTo),
        FormatPath(component.Content, relativeTo),
        component.Parent?.FullName,
        walk,
        children);
}

static int CompareComponents(CliComponentDto a, CliComponentDto b)
{
    int byType = string.CompareOrdinal(a.TypeId, b.TypeId);
    if (byType != 0)
    {
        return byType;
    }

    int byFullName = string.CompareOrdinal(a.FullName, b.FullName);
    if (byFullName != 0)
    {
        return byFullName;
    }

    return string.CompareOrdinal(a.Xml ?? string.Empty, b.Xml ?? string.Empty);
}

static string? FormatPath(string? path, string? relativeTo)
{
    if (string.IsNullOrEmpty(path))
    {
        return null;
    }

    return relativeTo is not null
        ? ToRelativePosix(relativeTo, path)
        : path.Replace('\\', '/');
}

static string ToRelativePosix(string baseDir, string fullPath) =>
    Path.GetRelativePath(baseDir, fullPath).Replace('\\', '/');

static void WriteJson<T>(T value, JsonTypeInfo<T> typeInfo)
{
    string json = JsonSerializer.Serialize(value, typeInfo);
    Console.Out.WriteLine(json);
}

static int Fail(string message, string type, int exitCode)
{
    string json = JsonSerializer.Serialize(new CliErrorDto(message, type), CliJsonContext.Default.CliErrorDto);
    Console.Error.WriteLine(json);
    return exitCode;
}

static void PrintHelp()
{
    Console.Out.WriteLine("""
        force-sdr - Native-AOT Salesforce metadata CLI (API 68.0 baseline)

        Usage:
          force-sdr --version
          force-sdr registry lookup <name>
          force-sdr registry suffix <suffix>
          force-sdr registry standard-value-sets
          force-sdr resolve <path> [--no-forceignore] [--expand-children] [--relative-to <baseDir>]
          force-sdr manifest generate <path> [--api-version 68.0] [--include <Type:FullName>...] [--no-forceignore] [--output <file>]
          force-sdr manifest parse <package.xml>
        """);
}
