using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ForceSdr.Cli;
using ForceSdr.Collections;
using ForceSdr.Convert;
using ForceSdr.Registry;
using ForceSdr.Resolve;

const string DefaultApiVersion = PackageManifest.DefaultApiVersion;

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
        "convert" => RunConvert(args[1..]),
        "stdio" => RunStdio(),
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
catch (ConversionException ex)
{
    return Fail(ex.Message, nameof(ConversionException), 1);
}
catch (InvalidUiBundleConfigException ex)
{
    return Fail(ex.Message, nameof(InvalidUiBundleConfigException), 1);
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

            WriteJson(ToTypeDto(access.GetTypeByName(args[1])), CliJsonContext.Default.CliMetadataTypeDto);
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

    CliResolveResultDto result = ExecuteResolve(new RegistryAccess(), targetPath, useFsForceIgnore, expandChildren, relativeTo);
    WriteJson(result, CliJsonContext.Default.CliResolveResultDto);
    return 0;
}

static int RunManifest(string[] args)
{
    if (args.Length == 0)
    {
        return Fail("Expected manifest subcommand: generate or parse.", "UsageError", 2);
    }

    return args[0] switch
    {
        "generate" => RunManifestGenerate(args[1..]),
        "parse" => RunManifestParse(args[1..]),
        _ => Fail($"Unknown manifest subcommand '{args[0]}'.", "UsageError", 2)
    };
}

static int RunManifestGenerate(string[] args)
{
    string? targetPath = null;
    string apiVersion = DefaultApiVersion;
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

                includeMembers.Add(ParseIncludeMember(args[++i]));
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

    CliManifestGenerateResultDto result = ExecuteManifestGenerate(
        new RegistryAccess(),
        targetPath,
        apiVersion,
        useFsForceIgnore,
        includeMembers);

    if (!string.IsNullOrEmpty(outputPath))
    {
        string fullOut = Path.GetFullPath(outputPath);
        string? outDir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        File.WriteAllText(fullOut, result.Xml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
    else
    {
        Console.Out.Write(result.Xml);
    }

    return 0;
}

static int RunManifestParse(string[] args)
{
    if (args.Length < 1)
    {
        return Fail("Usage: force-sdr manifest parse <package.xml>", "UsageError", 2);
    }

    CliManifestParseResultDto result = ExecuteManifestParse(new RegistryAccess(), args[0]);
    WriteJson(result, CliJsonContext.Default.CliManifestParseResultDto);
    return 0;
}

static int RunConvert(string[] args)
{
    string? targetPath = null;
    string? formatStr = null;
    string? outputDir = null;
    string? outputZip = null;
    bool returnBase64 = false;
    string apiVersion = DefaultApiVersion;
    bool useFsForceIgnore = true;
    var includeMembers = new List<MetadataMember>();

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--format":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing format after '--format'. Expected 'metadata' or 'source'.", "UsageError", 2);
                }

                formatStr = args[++i];
                break;

            case "--output-dir":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing directory after '--output-dir'.", "UsageError", 2);
                }

                outputDir = args[++i];
                break;

            case "--output-zip":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing file path after '--output-zip'.", "UsageError", 2);
                }

                outputZip = args[++i];
                break;

            case "--base64":
                returnBase64 = true;
                break;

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

                includeMembers.Add(ParseIncludeMember(args[++i]));
                break;

            case "--no-forceignore":
                useFsForceIgnore = false;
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

    if (string.IsNullOrEmpty(targetPath) || string.IsNullOrEmpty(formatStr))
    {
        return Fail("Usage: force-sdr convert <path> --format <metadata|source> [--output-dir <dir> | --output-zip <file> | --base64] [--api-version 68.0] [--include <Type:FullName>...] [--no-forceignore]", "UsageError", 2);
    }

    CliConvertResultDto result = ExecuteConvert(
        new RegistryAccess(),
        targetPath,
        formatStr,
        outputDir,
        outputZip,
        returnBase64,
        apiVersion,
        useFsForceIgnore,
        includeMembers);

    WriteJson(result, CliJsonContext.Default.CliConvertResultDto);
    return 0;
}

static int RunStdio()
{
    var registry = new RegistryAccess();
    string? line;
    while ((line = Console.In.ReadLine()) is not null)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            continue;
        }

        string? reqId = null;
        try
        {
            CliRpcRequestDto? request = JsonSerializer.Deserialize(line, CliNdjsonContext.Default.CliRpcRequestDto);
            if (request is null || string.IsNullOrEmpty(request.Method))
            {
                WriteRpcError(null, "Invalid JSON-RPC request: missing 'method'.", "InvalidRequest");
                continue;
            }

            reqId = request.Id;
            if (string.Equals(request.Method, "shutdown", StringComparison.Ordinal))
            {
                WriteRpcOk(reqId, new CliShutdownResultDto(true), CliNdjsonContext.Default.CliShutdownResultDto);
                return 0;
            }

            DispatchRpc(registry, reqId, request.Method, request.Params);
        }
        catch (Exception ex)
        {
            WriteRpcError(reqId, ex.Message, ex.GetType().Name);
        }
    }

    return 0;
}

static void DispatchRpc(RegistryAccess registry, string? id, string method, JsonElement? parameters)
{
    switch (method)
    {
        case "version":
            WriteRpcOk(
                id,
                new CliVersionDto("force-sdr", EmbeddedRegistryData.UpstreamSdrVersion, DefaultApiVersion),
                CliNdjsonContext.Default.CliVersionDto);
            break;

        case "registry.lookup":
        {
            CliRegistryLookupParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliRegistryLookupParams);
            WriteRpcOk(id, ToTypeDto(registry.GetTypeByName(p.Name)), CliNdjsonContext.Default.CliMetadataTypeDto);
            break;
        }

        case "registry.suffix":
        {
            CliRegistrySuffixParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliRegistrySuffixParams);
            MetadataType? bySuffix = registry.GetTypeBySuffix(p.Suffix);
            if (bySuffix is null)
            {
                WriteRpcError(id, $"No metadata type registered for suffix '{p.Suffix}'.", "MissingSuffix");
                return;
            }

            WriteRpcOk(id, ToTypeDto(bySuffix), CliNdjsonContext.Default.CliMetadataTypeDto);
            break;
        }

        case "registry.standardValueSets":
        {
            IReadOnlyList<string> fullNames = registry.StandardValueSets.FullNames;
            WriteRpcOk(
                id,
                new CliStandardValueSetsDto(fullNames.Count, fullNames),
                CliNdjsonContext.Default.CliStandardValueSetsDto);
            break;
        }

        case "resolve":
        {
            CliResolveParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliResolveParams);
            string? relTo = string.IsNullOrEmpty(p.RelativeTo) ? null : Path.GetFullPath(p.RelativeTo);
            CliResolveResultDto res = ExecuteResolve(
                registry,
                p.Path,
                p.UseForceIgnore ?? true,
                p.ExpandChildren ?? false,
                relTo);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliResolveResultDto);
            break;
        }

        case "manifest.generate":
        {
            CliManifestGenerateParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliManifestGenerateParams);
            List<MetadataMember> include = p.Include?
                .Select(m => new MetadataMember(m.FullName, m.Type))
                .ToList() ?? [];
            CliManifestGenerateResultDto res = ExecuteManifestGenerate(
                registry,
                p.Path,
                p.ApiVersion ?? DefaultApiVersion,
                p.UseForceIgnore ?? true,
                include);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliManifestGenerateResultDto);
            break;
        }

        case "manifest.parse":
        {
            CliManifestParseParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliManifestParseParams);
            WriteRpcOk(id, ExecuteManifestParse(registry, p.Path), CliNdjsonContext.Default.CliManifestParseResultDto);
            break;
        }

        case "convert":
        {
            CliConvertParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliConvertParams);
            List<MetadataMember> include = p.Include?
                .Select(m => new MetadataMember(m.FullName, m.Type))
                .ToList() ?? [];
            CliConvertResultDto res = ExecuteConvert(
                registry,
                p.Path,
                p.Format,
                p.OutputDir,
                p.OutputZip,
                p.ReturnZipBase64 ?? false,
                p.ApiVersion ?? DefaultApiVersion,
                p.UseForceIgnore ?? true,
                include);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliConvertResultDto);
            break;
        }

        default:
            WriteRpcError(id, $"Unknown RPC method '{method}'.", "MethodNotFound");
            break;
    }
}

static T DeserializeParams<T>(JsonElement? parameters, JsonTypeInfo<T> typeInfo)
{
    if (parameters is not { } el || el.ValueKind == JsonValueKind.Null)
    {
        throw new ArgumentException($"Missing required 'params' object for {typeof(T).Name}.");
    }

    return el.Deserialize(typeInfo)
        ?? throw new ArgumentException($"Invalid 'params' object for {typeof(T).Name}.");
}

static CliResolveResultDto ExecuteResolve(
    RegistryAccess registry,
    string targetPath,
    bool useFsForceIgnore,
    bool expandChildren,
    string? relativeTo)
{
    string fullTarget = Path.GetFullPath(targetPath);
    string displayRoot = relativeTo is not null ? ToRelativePosix(relativeTo, fullTarget) : fullTarget;
    if (displayRoot.Length == 0)
    {
        displayRoot = ".";
    }

    var resolver = new MetadataResolver(registry, useFsForceIgnore: useFsForceIgnore);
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
    return new CliResolveResultDto(displayRoot, dtos.Count, dtos);
}

static CliManifestGenerateResultDto ExecuteManifestGenerate(
    RegistryAccess registry,
    string targetPath,
    string apiVersion,
    bool useFsForceIgnore,
    IReadOnlyList<MetadataMember> includeMembers)
{
    ComponentSet? includeSet = includeMembers.Count > 0 ? new ComponentSet(includeMembers, registry) : null;
    ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
    {
        FsPaths = [Path.GetFullPath(targetPath)],
        Registry = registry,
        Include = includeSet,
        UseFsForceIgnore = useFsForceIgnore
    });
    set.SourceApiVersion = apiVersion;

    return new CliManifestGenerateResultDto(set.ResolveApiVersion(), set.GetPackageXml());
}

static CliManifestParseResultDto ExecuteManifestParse(RegistryAccess registry, string manifestPath)
{
    var resolver = new ManifestResolver(registry: registry);
    ResolvedManifest resolved = resolver.Resolve(Path.GetFullPath(manifestPath));
    var items = resolved.Components
        .Select(c => new CliManifestMemberDto(c.Type.Id, c.Type.Name, c.FullName))
        .OrderBy(c => c.TypeId, StringComparer.Ordinal)
        .ThenBy(c => c.FullName, StringComparer.Ordinal)
        .ToList();

    return new CliManifestParseResultDto(resolved.ApiVersion, resolved.FullName, items.Count, items);
}

static CliConvertResultDto ExecuteConvert(
    RegistryAccess registry,
    string targetPath,
    string formatStr,
    string? outputDir,
    string? outputZip,
    bool returnBase64,
    string apiVersion,
    bool useFsForceIgnore,
    IReadOnlyList<MetadataMember> includeMembers)
{
    MetadataFormat targetFormat = formatStr.ToLowerInvariant() switch
    {
        "metadata" or "mdapi" => MetadataFormat.Metadata,
        "source" or "sfdx" => MetadataFormat.Source,
        _ => throw new ArgumentException($"Invalid format '{formatStr}'. Expected 'metadata' or 'source'.")
    };

    ComponentSet? includeSet = includeMembers.Count > 0 ? new ComponentSet(includeMembers, registry) : null;
    ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
    {
        FsPaths = [Path.GetFullPath(targetPath)],
        Registry = registry,
        Include = includeSet,
        UseFsForceIgnore = useFsForceIgnore
    });
    set.SourceApiVersion = apiVersion;

    ConvertOutputOptions outputOptions;
    string outputType;
    if (!string.IsNullOrEmpty(outputDir))
    {
        outputOptions = new ConvertOutputOptions
        {
            Type = ConvertOutputType.Directory,
            OutputDirectory = outputDir,
            GenUniqueDir = false
        };
        outputType = "directory";
    }
    else
    {
        outputOptions = new ConvertOutputOptions
        {
            Type = ConvertOutputType.Zip,
            OutputZipPath = string.IsNullOrEmpty(outputZip) ? null : outputZip
        };
        outputType = "zip";
    }

    var converter = new MetadataConverter(registry);
    ConvertResult result = converter.Convert(set, targetFormat, outputOptions);
    string? base64 = returnBase64 && result.ZipBuffer is not null
        ? Convert.ToBase64String(result.ZipBuffer)
        : null;

    string[] sortedEntries = result.WrittenFiles.Order(StringComparer.Ordinal).ToArray();
    return new CliConvertResultDto(
        targetFormat == MetadataFormat.Metadata ? "metadata" : "source",
        outputType,
        result.PackagePath,
        set.Count,
        result.ZipFileCount,
        sortedEntries,
        base64);
}

static MetadataMember ParseIncludeMember(string spec)
{
    int colon = spec.IndexOf(':');
    if (colon <= 0 || colon >= spec.Length - 1)
    {
        throw new ArgumentException($"Invalid include value '{spec}'. Expected 'Type:FullName'.");
    }

    return new MetadataMember(spec[(colon + 1)..], spec[..colon]);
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

static void WriteRpcOk<T>(string? id, T result, JsonTypeInfo<T> typeInfo)
{
    JsonElement element = JsonSerializer.SerializeToElement(result, typeInfo);
    string json = JsonSerializer.Serialize(
        new CliRpcResponseDto(id, Ok: true, element, Error: null),
        CliNdjsonContext.Default.CliRpcResponseDto);
    Console.Out.WriteLine(json);
    Console.Out.Flush();
}

static void WriteRpcError(string? id, string message, string type)
{
    string json = JsonSerializer.Serialize(
        new CliRpcResponseDto(id, Ok: false, Result: null, new CliErrorDto(message, type)),
        CliNdjsonContext.Default.CliRpcResponseDto);
    Console.Out.WriteLine(json);
    Console.Out.Flush();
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
          force-sdr convert <path> --format <metadata|source> [--output-dir <dir> | --output-zip <file> | --base64] [--api-version 68.0] [--include <Type:FullName>...] [--no-forceignore]
          force-sdr stdio
        """);
}
