using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ForceSdr.Cli;
using ForceSdr.Client;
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
        "client" => await RunClientAsync(args[1..]),
        "stdio" => await RunStdioAsync(),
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
catch (MetadataApiException ex)
{
    return Fail(ex.Message, nameof(MetadataApiException), 1, NormalizeErrorCode(ex.FaultCode));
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

static RegistryAccess CreateRegistry(IReadOnlyList<string>? presets) =>
    presets is { Count: > 0 }
        ? RegistryAccess.WithPresets(presets.ToArray())
        : new RegistryAccess();

static int RunRegistry(string[] args)
{
    if (args.Length == 0)
    {
        return Fail("Expected registry subcommand: lookup, suffix, or standard-value-sets.", "UsageError", 2);
    }

    var presets = new List<string>();
    var positional = new List<string>();
    for (int i = 1; i < args.Length; i++)
    {
        if (args[i] == "--preset")
        {
            if (i + 1 >= args.Length)
            {
                return Fail("Missing preset name after '--preset'.", "UsageError", 2);
            }

            presets.Add(args[++i]);
        }
        else
        {
            positional.Add(args[i]);
        }
    }

    RegistryAccess access = CreateRegistry(presets);
    switch (args[0])
    {
        case "lookup":
            if (positional.Count < 1)
            {
                return Fail("Usage: force-sdr registry lookup <name> [--preset <name>...]", "UsageError", 2);
            }

            WriteJson(ToTypeDto(access.GetTypeByName(positional[0])), CliJsonContext.Default.CliMetadataTypeDto);
            return 0;

        case "suffix":
            if (positional.Count < 1)
            {
                return Fail("Usage: force-sdr registry suffix <suffix> [--preset <name>...]", "UsageError", 2);
            }

            MetadataType? bySuffix = access.GetTypeBySuffix(positional[0]);
            if (bySuffix is null)
            {
                return Fail($"No metadata type registered for suffix '{positional[0]}'.", "MissingSuffix", 1);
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
        return Fail("Usage: force-sdr resolve <path> [--no-forceignore] [--expand-children] [--relative-to <baseDir>] [--preset <name>...]", "UsageError", 2);
    }

    string? targetPath = null;
    bool useFsForceIgnore = true;
    bool expandChildren = false;
    string? relativeTo = null;
    var presets = new List<string>();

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

            case "--preset":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing preset name after '--preset'.", "UsageError", 2);
                }

                presets.Add(args[++i]);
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

    CliResolveResultDto result = ExecuteResolve(CreateRegistry(presets), targetPath, useFsForceIgnore, expandChildren, relativeTo);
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
    var presets = new List<string>();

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

            case "--preset":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing preset name after '--preset'.", "UsageError", 2);
                }

                presets.Add(args[++i]);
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
        return Fail("Usage: force-sdr manifest generate <path> [--api-version 68.0] [--include <Type:FullName>...] [--preset <name>...] [--no-forceignore] [--output <file>]", "UsageError", 2);
    }

    CliManifestGenerateResultDto result = ExecuteManifestGenerate(
        CreateRegistry(presets),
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
    string? manifestPath = null;
    var presets = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--preset")
        {
            if (i + 1 >= args.Length)
            {
                return Fail("Missing preset name after '--preset'.", "UsageError", 2);
            }

            presets.Add(args[++i]);
        }
        else if (manifestPath is null)
        {
            manifestPath = args[i];
        }
        else
        {
            return Fail($"Unexpected argument '{args[i]}'.", "UsageError", 2);
        }
    }

    if (string.IsNullOrEmpty(manifestPath))
    {
        return Fail("Usage: force-sdr manifest parse <package.xml> [--preset <name>...]", "UsageError", 2);
    }

    CliManifestParseResultDto result = ExecuteManifestParse(CreateRegistry(presets), manifestPath);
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
    var presets = new List<string>();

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

            case "--preset":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing preset name after '--preset'.", "UsageError", 2);
                }

                presets.Add(args[++i]);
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
        return Fail("Usage: force-sdr convert <path> --format <metadata|source> [--output-dir <dir> | --output-zip <file> | --base64] [--api-version 68.0] [--include <Type:FullName>...] [--preset <name>...] [--no-forceignore]", "UsageError", 2);
    }

    CliConvertResultDto result = ExecuteConvert(
        CreateRegistry(presets),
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

static Task<int> RunClientAsync(string[] args)
{
    if (args.Length == 0)
    {
        return Task.FromResult(Fail("Expected client subcommand: list, deploy, quick-deploy, cancel-deploy, or retrieve.", "UsageError", 2));
    }

    return args[0] switch
    {
        "list" => RunClientListAsync(args[1..]),
        "deploy" => RunClientDeployAsync(args[1..]),
        "quick-deploy" => RunClientQuickDeployAsync(args[1..]),
        "cancel-deploy" => RunClientCancelDeployAsync(args[1..]),
        "retrieve" => RunClientRetrieveAsync(args[1..]),
        _ => Task.FromResult(Fail($"Unknown client subcommand '{args[0]}'.", "UsageError", 2))
    };
}

static async Task<int> RunClientListAsync(string[] args)
{
    var queries = new List<ListMetadataQuery>();
    string? instanceUrl = null;
    string accessTokenEnv = "SF_ACCESS_TOKEN";
    bool tokenFromStdin = false;
    string apiVersion = DefaultApiVersion;
    var presets = new List<string>();

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--type":
                if (i + 1 >= args.Length)
                {
                    return Fail("Missing <Type[:Folder]> value after '--type'.", "UsageError", 2);
                }

                string spec = args[++i];
                int colon = spec.IndexOf(':');
                queries.Add(colon > 0 && colon < spec.Length - 1
                    ? new ListMetadataQuery(spec[..colon], spec[(colon + 1)..])
                    : new ListMetadataQuery(spec));
                break;

            case "--instance-url":
                instanceUrl = RequireValue(args, ref i, "--instance-url");
                break;

            case "--access-token-env":
                accessTokenEnv = RequireValue(args, ref i, "--access-token-env");
                break;

            case "--access-token-stdin":
                tokenFromStdin = true;
                break;

            case "--api-version":
                apiVersion = RequireValue(args, ref i, "--api-version");
                break;

            case "--preset":
                presets.Add(RequireValue(args, ref i, "--preset"));
                break;

            default:
                return Fail($"Unexpected argument '{args[i]}'.", "UsageError", 2);
        }
    }

    if (queries.Count == 0)
    {
        return Fail("Usage: force-sdr client list --type <Type[:Folder]>... [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]", "UsageError", 2);
    }

    (string resolvedUrl, string resolvedToken) = ResolveAuth(instanceUrl, directToken: null, accessTokenEnv, tokenFromStdin);
    CliClientListResultDto result = await ExecuteClientListAsync(
        CreateRegistry(presets),
        resolvedUrl,
        resolvedToken,
        apiVersion,
        queries);

    WriteJson(result, CliJsonContext.Default.CliClientListResultDto);
    return 0;
}

static async Task<int> RunClientDeployAsync(string[] args)
{
    string? targetPath = null;
    string? instanceUrl = null;
    string accessTokenEnv = "SF_ACCESS_TOKEN";
    bool tokenFromStdin = false;
    string apiVersion = DefaultApiVersion;
    bool checkOnly = false;
    bool useRest = false;
    string? testLevelStr = null;
    var runTests = new List<string>();
    bool ignoreWarnings = false;
    bool rollbackOnError = true;
    bool useForceIgnore = true;
    int? pollIntervalMs = null;
    int? timeoutSeconds = null;
    var includeMembers = new List<MetadataMember>();
    var presets = new List<string>();

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--instance-url":
                instanceUrl = RequireValue(args, ref i, "--instance-url");
                break;

            case "--access-token-env":
                accessTokenEnv = RequireValue(args, ref i, "--access-token-env");
                break;

            case "--access-token-stdin":
                tokenFromStdin = true;
                break;

            case "--api-version":
                apiVersion = RequireValue(args, ref i, "--api-version");
                break;

            case "--check-only":
                checkOnly = true;
                break;

            case "--rest":
                useRest = true;
                break;

            case "--test-level":
                testLevelStr = RequireValue(args, ref i, "--test-level");
                break;

            case "--run-tests":
                runTests.Add(RequireValue(args, ref i, "--run-tests"));
                break;

            case "--ignore-warnings":
                ignoreWarnings = true;
                break;

            case "--no-rollback":
                rollbackOnError = false;
                break;

            case "--no-forceignore":
                useForceIgnore = false;
                break;

            case "--include":
                includeMembers.Add(ParseIncludeMember(RequireValue(args, ref i, "--include")));
                break;

            case "--preset":
                presets.Add(RequireValue(args, ref i, "--preset"));
                break;

            case "--poll-interval-ms":
                pollIntervalMs = ParsePositiveInt(RequireValue(args, ref i, "--poll-interval-ms"), "--poll-interval-ms");
                break;

            case "--timeout-seconds":
                timeoutSeconds = ParsePositiveInt(RequireValue(args, ref i, "--timeout-seconds"), "--timeout-seconds");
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
        return Fail("Usage: force-sdr client deploy <path> [--check-only] [--rest] [--test-level <level>] [--run-tests <cls>...] [--ignore-warnings] [--no-rollback] [--include <Type:FullName>...] [--preset <name>...] [--no-forceignore] [--poll-interval-ms <ms>] [--timeout-seconds <sec>] [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]", "UsageError", 2);
    }

    (string resolvedUrl, string resolvedToken) = ResolveAuth(instanceUrl, directToken: null, accessTokenEnv, tokenFromStdin);
    CliClientDeployResultDto result = await ExecuteClientDeployAsync(
        CreateRegistry(presets),
        resolvedUrl,
        resolvedToken,
        apiVersion,
        targetPath,
        checkOnly,
        useRest,
        testLevelStr,
        runTests,
        ignoreWarnings,
        rollbackOnError,
        useForceIgnore,
        includeMembers,
        CreatePollingOptions(pollIntervalMs, timeoutSeconds));

    WriteJson(result, CliJsonContext.Default.CliClientDeployResultDto);
    return result.Success ? 0 : 1;
}

static async Task<int> RunClientQuickDeployAsync(string[] args)
{
    string? validationId = null;
    bool useRest = false;
    string? instanceUrl = null;
    string accessTokenEnv = "SF_ACCESS_TOKEN";
    bool tokenFromStdin = false;
    string apiVersion = DefaultApiVersion;
    int? pollIntervalMs = null;
    int? timeoutSeconds = null;

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--validation-id":
                validationId = RequireValue(args, ref i, "--validation-id");
                break;

            case "--rest":
                useRest = true;
                break;

            case "--instance-url":
                instanceUrl = RequireValue(args, ref i, "--instance-url");
                break;

            case "--access-token-env":
                accessTokenEnv = RequireValue(args, ref i, "--access-token-env");
                break;

            case "--access-token-stdin":
                tokenFromStdin = true;
                break;

            case "--api-version":
                apiVersion = RequireValue(args, ref i, "--api-version");
                break;

            case "--poll-interval-ms":
                pollIntervalMs = ParsePositiveInt(RequireValue(args, ref i, "--poll-interval-ms"), "--poll-interval-ms");
                break;

            case "--timeout-seconds":
                timeoutSeconds = ParsePositiveInt(RequireValue(args, ref i, "--timeout-seconds"), "--timeout-seconds");
                break;

            default:
                return Fail($"Unexpected argument '{args[i]}'.", "UsageError", 2);
        }
    }

    if (string.IsNullOrWhiteSpace(validationId))
    {
        return Fail("Usage: force-sdr client quick-deploy --validation-id <id> [--rest] [--poll-interval-ms <ms>] [--timeout-seconds <sec>] [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]", "UsageError", 2);
    }

    (string resolvedUrl, string resolvedToken) = ResolveAuth(instanceUrl, directToken: null, accessTokenEnv, tokenFromStdin);
    CliClientDeployResultDto result = await ExecuteClientQuickDeployAsync(
        resolvedUrl,
        resolvedToken,
        apiVersion,
        validationId,
        useRest,
        CreatePollingOptions(pollIntervalMs, timeoutSeconds));

    WriteJson(result, CliJsonContext.Default.CliClientDeployResultDto);
    return result.Success ? 0 : 1;
}

static async Task<int> RunClientCancelDeployAsync(string[] args)
{
    string? deployId = null;
    string? instanceUrl = null;
    string accessTokenEnv = "SF_ACCESS_TOKEN";
    bool tokenFromStdin = false;
    string apiVersion = DefaultApiVersion;

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--deploy-id":
                deployId = RequireValue(args, ref i, "--deploy-id");
                break;

            case "--instance-url":
                instanceUrl = RequireValue(args, ref i, "--instance-url");
                break;

            case "--access-token-env":
                accessTokenEnv = RequireValue(args, ref i, "--access-token-env");
                break;

            case "--access-token-stdin":
                tokenFromStdin = true;
                break;

            case "--api-version":
                apiVersion = RequireValue(args, ref i, "--api-version");
                break;

            default:
                return Fail($"Unexpected argument '{args[i]}'.", "UsageError", 2);
        }
    }

    if (string.IsNullOrWhiteSpace(deployId))
    {
        return Fail("Usage: force-sdr client cancel-deploy --deploy-id <id> [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]", "UsageError", 2);
    }

    (string resolvedUrl, string resolvedToken) = ResolveAuth(instanceUrl, directToken: null, accessTokenEnv, tokenFromStdin);
    CliClientCancelDeployResultDto result = await ExecuteClientCancelDeployAsync(
        resolvedUrl,
        resolvedToken,
        apiVersion,
        deployId);

    WriteJson(result, CliJsonContext.Default.CliClientCancelDeployResultDto);
    return 0;
}

static async Task<int> RunClientRetrieveAsync(string[] args)
{
    string? outputDir = null;
    string? sourcePath = null;
    string formatStr = "source";
    bool merge = false;
    string? instanceUrl = null;
    string accessTokenEnv = "SF_ACCESS_TOKEN";
    bool tokenFromStdin = false;
    string apiVersion = DefaultApiVersion;
    int? pollIntervalMs = null;
    int? timeoutSeconds = null;
    var includeMembers = new List<MetadataMember>();
    var presets = new List<string>();

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--output-dir":
                outputDir = RequireValue(args, ref i, "--output-dir");
                break;

            case "--source-path":
                sourcePath = RequireValue(args, ref i, "--source-path");
                break;

            case "--format":
                formatStr = RequireValue(args, ref i, "--format");
                break;

            case "--merge":
                merge = true;
                break;

            case "--include":
                includeMembers.Add(ParseIncludeMember(RequireValue(args, ref i, "--include")));
                break;

            case "--preset":
                presets.Add(RequireValue(args, ref i, "--preset"));
                break;

            case "--instance-url":
                instanceUrl = RequireValue(args, ref i, "--instance-url");
                break;

            case "--access-token-env":
                accessTokenEnv = RequireValue(args, ref i, "--access-token-env");
                break;

            case "--access-token-stdin":
                tokenFromStdin = true;
                break;

            case "--api-version":
                apiVersion = RequireValue(args, ref i, "--api-version");
                break;

            case "--poll-interval-ms":
                pollIntervalMs = ParsePositiveInt(RequireValue(args, ref i, "--poll-interval-ms"), "--poll-interval-ms");
                break;

            case "--timeout-seconds":
                timeoutSeconds = ParsePositiveInt(RequireValue(args, ref i, "--timeout-seconds"), "--timeout-seconds");
                break;

            default:
                return Fail($"Unexpected argument '{args[i]}'.", "UsageError", 2);
        }
    }

    if (string.IsNullOrEmpty(outputDir) || (string.IsNullOrEmpty(sourcePath) && includeMembers.Count == 0))
    {
        return Fail("Usage: force-sdr client retrieve --output-dir <dir> [--source-path <path>] [--include <Type:FullName>...] [--format <source|metadata>] [--merge] [--preset <name>...] [--poll-interval-ms <ms>] [--timeout-seconds <sec>] [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]", "UsageError", 2);
    }

    (string resolvedUrl, string resolvedToken) = ResolveAuth(instanceUrl, directToken: null, accessTokenEnv, tokenFromStdin);
    CliClientRetrieveResultDto result = await ExecuteClientRetrieveAsync(
        CreateRegistry(presets),
        resolvedUrl,
        resolvedToken,
        apiVersion,
        outputDir,
        sourcePath,
        includeMembers,
        formatStr,
        merge,
        CreatePollingOptions(pollIntervalMs, timeoutSeconds));

    WriteJson(result, CliJsonContext.Default.CliClientRetrieveResultDto);
    return result.Success ? 0 : 1;
}

static async Task<int> RunStdioAsync()
{
    var defaultRegistry = new RegistryAccess();
    using var sharedHttp = new HttpClient(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 16
    });
    using var concurrency = new SemaphoreSlim(16, 16);
    var inFlight = new List<Task>();

    string? line;
    while ((line = await Console.In.ReadLineAsync()) is not null)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            continue;
        }

        CliRpcRequestDto? request;
        try
        {
            request = JsonSerializer.Deserialize(line, CliNdjsonContext.Default.CliRpcRequestDto);
        }
        catch (Exception ex)
        {
            WriteRpcError(null, ex.Message, ex.GetType().Name);
            continue;
        }

        if (request is null || string.IsNullOrEmpty(request.Method))
        {
            WriteRpcError(null, "Invalid JSON-RPC request: missing 'method'.", "InvalidRequest");
            continue;
        }

        string? reqId = request.Id;
        if (string.Equals(request.Method, "shutdown", StringComparison.Ordinal))
        {
            await Task.WhenAll(inFlight);
            WriteRpcOk(reqId, new CliShutdownResultDto(true), CliNdjsonContext.Default.CliShutdownResultDto);
            return 0;
        }

        if (inFlight.Count >= 32)
        {
            inFlight.RemoveAll(static t => t.IsCompleted);
        }

        string method = request.Method;
        JsonElement? parameters = request.Params;
        inFlight.Add(Task.Run(async () =>
        {
            await concurrency.WaitAsync().ConfigureAwait(false);
            try
            {
                await DispatchRpcAsync(defaultRegistry, sharedHttp, reqId, method, parameters).ConfigureAwait(false);
            }
            catch (MetadataApiException ex)
            {
                WriteRpcError(reqId, ex.Message, ex.GetType().Name, NormalizeErrorCode(ex.FaultCode));
            }
            catch (Exception ex)
            {
                WriteRpcError(reqId, ex.Message, ex.GetType().Name);
            }
            finally
            {
                concurrency.Release();
            }
        }));
    }

    await Task.WhenAll(inFlight);
    return 0;
}

static async Task DispatchRpcAsync(RegistryAccess defaultRegistry, HttpClient sharedHttp, string? id, string method, JsonElement? parameters)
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
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            WriteRpcOk(id, ToTypeDto(reg.GetTypeByName(p.Name)), CliNdjsonContext.Default.CliMetadataTypeDto);
            break;
        }

        case "registry.suffix":
        {
            CliRegistrySuffixParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliRegistrySuffixParams);
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            MetadataType? bySuffix = reg.GetTypeBySuffix(p.Suffix);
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
            IReadOnlyList<string> fullNames = defaultRegistry.StandardValueSets.FullNames;
            WriteRpcOk(
                id,
                new CliStandardValueSetsDto(fullNames.Count, fullNames),
                CliNdjsonContext.Default.CliStandardValueSetsDto);
            break;
        }

        case "resolve":
        {
            CliResolveParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliResolveParams);
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            string? relTo = string.IsNullOrEmpty(p.RelativeTo) ? null : Path.GetFullPath(p.RelativeTo);
            CliResolveResultDto res = ExecuteResolve(
                reg,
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
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            List<MetadataMember> include = p.Include?
                .Select(m => new MetadataMember(m.FullName, m.Type))
                .ToList() ?? [];
            CliManifestGenerateResultDto res = ExecuteManifestGenerate(
                reg,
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
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            WriteRpcOk(id, ExecuteManifestParse(reg, p.Path), CliNdjsonContext.Default.CliManifestParseResultDto);
            break;
        }

        case "convert":
        {
            CliConvertParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliConvertParams);
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            List<MetadataMember> include = p.Include?
                .Select(m => new MetadataMember(m.FullName, m.Type))
                .ToList() ?? [];
            CliConvertResultDto res = ExecuteConvert(
                reg,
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

        case "client.list":
        {
            CliClientListParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliClientListParams);
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            (string url, string token) = ResolveAuth(p.InstanceUrl, p.AccessToken, "SF_ACCESS_TOKEN", tokenFromStdin: false);
            List<ListMetadataQuery> queries = p.Queries
                .Select(q => new ListMetadataQuery(q.Type, q.Folder))
                .ToList();
            CliClientListResultDto res = await ExecuteClientListAsync(
                reg, url, token, p.ApiVersion ?? DefaultApiVersion, queries, sharedHttp);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliClientListResultDto);
            break;
        }

        case "client.deploy":
        {
            CliClientDeployParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliClientDeployParams);
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            (string url, string token) = ResolveAuth(p.InstanceUrl, p.AccessToken, "SF_ACCESS_TOKEN", tokenFromStdin: false);
            List<MetadataMember> include = p.Include?
                .Select(m => new MetadataMember(m.FullName, m.Type))
                .ToList() ?? [];
            CliClientDeployResultDto res = await ExecuteClientDeployAsync(
                reg,
                url,
                token,
                p.ApiVersion ?? DefaultApiVersion,
                p.Path,
                p.CheckOnly ?? false,
                p.UseRest ?? false,
                p.TestLevel,
                p.RunTests ?? [],
                p.IgnoreWarnings ?? false,
                p.RollbackOnError ?? true,
                p.UseForceIgnore ?? true,
                include,
                CreatePollingOptions(p.PollIntervalMs, p.TimeoutSeconds),
                sharedHttp);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliClientDeployResultDto);
            break;
        }

        case "client.quickDeploy":
        {
            CliClientQuickDeployParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliClientQuickDeployParams);
            (string url, string token) = ResolveAuth(p.InstanceUrl, p.AccessToken, "SF_ACCESS_TOKEN", tokenFromStdin: false);
            CliClientDeployResultDto res = await ExecuteClientQuickDeployAsync(
                url,
                token,
                p.ApiVersion ?? DefaultApiVersion,
                p.ValidationId,
                p.UseRest ?? false,
                CreatePollingOptions(p.PollIntervalMs, p.TimeoutSeconds),
                sharedHttp);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliClientDeployResultDto);
            break;
        }

        case "client.cancelDeploy":
        {
            CliClientCancelDeployParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliClientCancelDeployParams);
            (string url, string token) = ResolveAuth(p.InstanceUrl, p.AccessToken, "SF_ACCESS_TOKEN", tokenFromStdin: false);
            CliClientCancelDeployResultDto res = await ExecuteClientCancelDeployAsync(
                url,
                token,
                p.ApiVersion ?? DefaultApiVersion,
                p.DeployId,
                sharedHttp);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliClientCancelDeployResultDto);
            break;
        }

        case "client.retrieve":
        {
            CliClientRetrieveParams p = DeserializeParams(parameters, CliNdjsonContext.Default.CliClientRetrieveParams);
            RegistryAccess reg = p.Presets is { Count: > 0 } ? CreateRegistry(p.Presets) : defaultRegistry;
            (string url, string token) = ResolveAuth(p.InstanceUrl, p.AccessToken, "SF_ACCESS_TOKEN", tokenFromStdin: false);
            List<MetadataMember> include = p.Include?
                .Select(m => new MetadataMember(m.FullName, m.Type))
                .ToList() ?? [];
            CliClientRetrieveResultDto res = await ExecuteClientRetrieveAsync(
                reg,
                url,
                token,
                p.ApiVersion ?? DefaultApiVersion,
                p.OutputDir,
                p.SourcePath,
                include,
                p.Format ?? "source",
                p.Merge ?? false,
                CreatePollingOptions(p.PollIntervalMs, p.TimeoutSeconds),
                sharedHttp);
            WriteRpcOk(id, res, CliNdjsonContext.Default.CliClientRetrieveResultDto);
            break;
        }

        default:
            WriteRpcError(id, $"Unknown RPC method '{method}'.", "MethodNotFound");
            break;
    }
}

static string RequireValue(string[] args, ref int index, string flag)
{
    if (index + 1 >= args.Length)
    {
        throw new ArgumentException($"Missing value after '{flag}'.");
    }

    return args[++index];
}

static (string InstanceUrl, string AccessToken) ResolveAuth(
    string? instanceUrl,
    string? directToken,
    string accessTokenEnv,
    bool tokenFromStdin)
{
    string? url = !string.IsNullOrWhiteSpace(instanceUrl)
        ? instanceUrl.Trim()
        : Environment.GetEnvironmentVariable("SF_INSTANCE_URL")?.Trim();
    if (string.IsNullOrEmpty(url))
    {
        throw new ArgumentException("Missing instance URL. Provide --instance-url or set SF_INSTANCE_URL.");
    }

    string? token = directToken;
    if (string.IsNullOrWhiteSpace(token))
    {
        token = tokenFromStdin
            ? Console.In.ReadLine()?.Trim()
            : Environment.GetEnvironmentVariable(accessTokenEnv)?.Trim();
    }

    if (string.IsNullOrWhiteSpace(token))
    {
        throw new ArgumentException(
            tokenFromStdin
                ? "No access token received on stdin."
                : $"Missing access token. Set environment variable '{accessTokenEnv}' or pass --access-token-stdin.");
    }

    return (url, token);
}

static async Task<CliClientListResultDto> ExecuteClientListAsync(
    RegistryAccess registry,
    string instanceUrl,
    string accessToken,
    string apiVersion,
    IReadOnlyList<ListMetadataQuery> queries,
    HttpClient? httpClient = null)
{
    var connection = new StaticMetadataConnection(new Uri(instanceUrl), accessToken, apiVersion);
    using var client = new MetadataApiClient(connection, httpClient: httpClient, registry: registry);
    IReadOnlyList<FileProperties> items = await client.ListMetadataAsync(queries);
    var dtos = items
        .OrderBy(i => i.Type, StringComparer.Ordinal)
        .ThenBy(i => i.FullName, StringComparer.Ordinal)
        .Select(ToFilePropertiesDto)
        .ToList();
    return new CliClientListResultDto(connection.ApiVersion, dtos.Count, dtos);
}

static int ParsePositiveInt(string value, string name)
{
    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
    {
        throw new ArgumentException($"Invalid value '{value}' for '{name}'. Expected a positive integer.");
    }

    return parsed;
}

static PollingOptions? CreatePollingOptions(int? pollIntervalMs, int? timeoutSeconds)
{
    if (pollIntervalMs is null && timeoutSeconds is null)
    {
        return null;
    }

    if (pollIntervalMs is <= 0)
    {
        throw new ArgumentException($"Invalid pollIntervalMs '{pollIntervalMs}'. Expected a positive integer.");
    }

    if (timeoutSeconds is <= 0)
    {
        throw new ArgumentException($"Invalid timeoutSeconds '{timeoutSeconds}'. Expected a positive integer.");
    }

    PollingOptions defaults = PollingOptions.Default;
    return new PollingOptions
    {
        PollInterval = pollIntervalMs is int ms ? TimeSpan.FromMilliseconds(ms) : defaults.PollInterval,
        Timeout = timeoutSeconds is int sec ? TimeSpan.FromSeconds(sec) : defaults.Timeout,
        MaxRetryableErrors = defaults.MaxRetryableErrors
    };
}

static async Task<CliClientDeployResultDto> ExecuteClientDeployAsync(
    RegistryAccess registry,
    string instanceUrl,
    string accessToken,
    string apiVersion,
    string targetPath,
    bool checkOnly,
    bool useRest,
    string? testLevelStr,
    IReadOnlyList<string> runTests,
    bool ignoreWarnings,
    bool rollbackOnError,
    bool useForceIgnore,
    IReadOnlyList<MetadataMember> includeMembers,
    PollingOptions? polling,
    HttpClient? httpClient = null)
{
    TestLevel? testLevel = null;
    if (!string.IsNullOrEmpty(testLevelStr))
    {
        if (!Enum.TryParse(testLevelStr, ignoreCase: true, out TestLevel parsed))
        {
            throw new ArgumentException($"Invalid test level '{testLevelStr}'.");
        }

        testLevel = parsed;
    }

    ComponentSet? includeSet = includeMembers.Count > 0 ? new ComponentSet(includeMembers, registry) : null;
    ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
    {
        FsPaths = [Path.GetFullPath(targetPath)],
        Registry = registry,
        Include = includeSet,
        UseFsForceIgnore = useForceIgnore
    });
    set.ApiVersion = apiVersion;
    set.SourceApiVersion = apiVersion;

    var connection = new StaticMetadataConnection(new Uri(instanceUrl), accessToken, apiVersion);
    using var client = new MetadataApiClient(connection, httpClient: httpClient, registry: registry, defaultPollingOptions: polling);
    DeployOperationResult result = await client.DeployAsync(
        set,
        new DeployOptions
        {
            CheckOnly = checkOnly,
            UseRest = useRest,
            TestLevel = testLevel,
            RunTests = runTests.Count > 0 ? runTests : null,
            IgnoreWarnings = ignoreWarnings,
            RollbackOnError = rollbackOnError,
            SinglePackage = true
        },
        polling: polling);

    return ToDeployResultDto(result, useRest);
}

static async Task<CliClientDeployResultDto> ExecuteClientQuickDeployAsync(
    string instanceUrl,
    string accessToken,
    string apiVersion,
    string validationId,
    bool useRest,
    PollingOptions? polling,
    HttpClient? httpClient = null)
{
    if (string.IsNullOrWhiteSpace(validationId))
    {
        throw new ArgumentException("Validation ID must not be empty.");
    }

    PollingOptions effectivePolling = polling ?? PollingOptions.Default;
    var connection = new StaticMetadataConnection(new Uri(instanceUrl), accessToken, apiVersion);
    using var client = new MetadataApiClient(connection, httpClient: httpClient, defaultPollingOptions: effectivePolling);

    string deployId = await client.DeployRecentValidationAsync(validationId.Trim(), useRest);
    if (string.IsNullOrWhiteSpace(deployId))
    {
        throw new MetadataApiException("deployRecentValidation returned an empty deploy ID.");
    }

    DateTimeOffset deadline = DateTimeOffset.UtcNow + effectivePolling.Timeout;
    while (true)
    {
        DeployStatus status = await client.CheckDeployStatusAsync(deployId, includeDetails: true, useRest);
        if (status.Done)
        {
            return ToDeployResultDto(
                new DeployOperationResult(status, Components: null, ZipSize: 0, ZipFileCount: null),
                useRest);
        }

        if (DateTimeOffset.UtcNow >= deadline)
        {
            throw new MetadataApiException(
                $"Quick deploy polling timed out after {effectivePolling.Timeout}. Process Id = {deployId}");
        }

        await Task.Delay(effectivePolling.PollInterval);
    }
}

static async Task<CliClientCancelDeployResultDto> ExecuteClientCancelDeployAsync(
    string instanceUrl,
    string accessToken,
    string apiVersion,
    string deployId,
    HttpClient? httpClient = null)
{
    if (string.IsNullOrWhiteSpace(deployId))
    {
        throw new ArgumentException("Deploy ID must not be empty.");
    }

    var connection = new StaticMetadataConnection(new Uri(instanceUrl), accessToken, apiVersion);
    using var client = new MetadataApiClient(connection, httpClient: httpClient);
    CancelDeployResult result = await client.CancelDeployAsync(deployId.Trim());
    return new CliClientCancelDeployResultDto(result.Id, result.Done);
}

static CliClientDeployResultDto ToDeployResultDto(DeployOperationResult result, bool usedRest)
{
    var frDtos = result.GetFileResponses().Select(ToFileResponseDto).ToList();
    var diagDtos = result.GetDiagnostics()
        .Select(d => new CliDiagnosticDto(d.Error, d.ProblemType, d.FilePath, d.LineNumber, d.ColumnNumber))
        .ToList();
    var failureDtos = result.Status.Details?.ComponentFailures
        .Select(f => new CliDeployFailureDto(
            f.ComponentType,
            f.FullName,
            f.FileName,
            f.Problem,
            f.ProblemType,
            f.LineNumber,
            f.ColumnNumber))
        .ToList() ?? [];
    var testFailureDtos = result.Status.Details?.RunTestResult?.Failures
        .Select(f => new CliTestFailureDto(
            f.Name,
            f.MethodName,
            f.Message,
            f.StackTrace,
            f.Type,
            f.Time))
        .ToList() ?? [];

    return new CliClientDeployResultDto(
        result.Status.Id,
        result.Status.Status.ToString(),
        result.Status.Success,
        result.Status.Done,
        result.Status.CheckOnly,
        usedRest,
        result.Status.NumberComponentsDeployed,
        result.Status.NumberComponentsTotal,
        result.Status.NumberComponentErrors,
        result.Status.NumberTestsCompleted,
        result.Status.NumberTestsTotal,
        result.Status.NumberTestErrors,
        result.Status.ErrorMessage,
        frDtos,
        diagDtos,
        failureDtos,
        testFailureDtos);
}

static async Task<CliClientRetrieveResultDto> ExecuteClientRetrieveAsync(
    RegistryAccess registry,
    string instanceUrl,
    string accessToken,
    string apiVersion,
    string outputDir,
    string? sourcePath,
    IReadOnlyList<MetadataMember> includeMembers,
    string formatStr,
    bool merge,
    PollingOptions? polling,
    HttpClient? httpClient = null)
{
    MetadataFormat targetFormat = formatStr.ToLowerInvariant() switch
    {
        "source" or "sfdx" => MetadataFormat.Source,
        "metadata" or "mdapi" => MetadataFormat.Metadata,
        _ => throw new ArgumentException($"Invalid format '{formatStr}'. Expected 'source' or 'metadata'.")
    };

    ComponentSet set;
    if (!string.IsNullOrEmpty(sourcePath))
    {
        ComponentSet? includeSet = includeMembers.Count > 0 ? new ComponentSet(includeMembers, registry) : null;
        set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = [Path.GetFullPath(sourcePath)],
            Registry = registry,
            Include = includeSet,
            UseFsForceIgnore = true
        });
    }
    else
    {
        set = new ComponentSet(includeMembers, registry);
    }

    set.ApiVersion = apiVersion;
    set.SourceApiVersion = apiVersion;

    var connection = new StaticMetadataConnection(new Uri(instanceUrl), accessToken, apiVersion);
    using var client = new MetadataApiClient(connection, httpClient: httpClient, registry: registry, defaultPollingOptions: polling);
    RetrieveOperationResult result = await client.RetrieveToDirectoryAsync(
        set,
        Path.GetFullPath(outputDir),
        targetFormat,
        polling: polling,
        merge: merge);

    var frDtos = result.GetFileResponses().Select(ToFileResponseDto).ToList();
    var msgDtos = result.Status.Messages
        .Select(m => new CliRetrieveMessageDto(m.FileName, m.Problem))
        .ToList();
    var fpDtos = result.Status.FileProperties
        .Select(ToFilePropertiesDto)
        .ToList();
    return new CliClientRetrieveResultDto(
        result.Status.Id,
        result.Status.Status.ToString(),
        result.Status.Success,
        result.Status.Done,
        result.OutputDirectory,
        result.ZipBytes?.Length ?? 0,
        result.WrittenFiles?.Order(StringComparer.Ordinal).ToArray() ?? [],
        frDtos,
        result.Status.ErrorMessage,
        result.Status.ErrorStatusCode,
        msgDtos,
        fpDtos);
}

static CliFilePropertiesDto ToFilePropertiesDto(FileProperties i) =>
    new(
        i.Type,
        i.FullName,
        i.FileName,
        i.Id,
        i.CreatedDate,
        i.LastModifiedDate,
        i.ManageableState,
        i.NamespacePrefix,
        i.CreatedById,
        i.CreatedByName,
        i.LastModifiedById,
        i.LastModifiedByName);

static CliFileResponseDto ToFileResponseDto(FileResponse r) =>
    new(r.FullName, r.Type, r.State.ToString(), r.FilePath, r.Error, r.ProblemType, r.LineNumber, r.ColumnNumber);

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
        ? System.Convert.ToBase64String(result.ZipBuffer)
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
        component.Type.DirectoryName,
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
    lock (StdioSync.StdoutLock)
    {
        Console.Out.WriteLine(json);
        Console.Out.Flush();
    }
}

static string? NormalizeErrorCode(string? faultCode) =>
    faultCode is not null && faultCode.StartsWith("sf:", StringComparison.Ordinal) && faultCode.Length > 3
        ? faultCode[3..]
        : faultCode;

static void WriteRpcError(string? id, string message, string type, string? errorCode = null)
{
    string json = JsonSerializer.Serialize(
        new CliRpcResponseDto(id, Ok: false, Result: null, new CliErrorDto(message, type, errorCode)),
        CliNdjsonContext.Default.CliRpcResponseDto);
    lock (StdioSync.StdoutLock)
    {
        Console.Out.WriteLine(json);
        Console.Out.Flush();
    }
}

static int Fail(string message, string type, int exitCode, string? errorCode = null)
{
    string json = JsonSerializer.Serialize(new CliErrorDto(message, type, errorCode), CliJsonContext.Default.CliErrorDto);
    Console.Error.WriteLine(json);
    return exitCode;
}

static void PrintHelp()
{
    Console.Out.WriteLine("""
        force-sdr - Native-AOT Salesforce metadata CLI (API 68.0 baseline)

        Usage:
          force-sdr --version
          force-sdr registry lookup <name> [--preset <name>...]
          force-sdr registry suffix <suffix> [--preset <name>...]
          force-sdr registry standard-value-sets
          force-sdr resolve <path> [--no-forceignore] [--expand-children] [--relative-to <baseDir>] [--preset <name>...]
          force-sdr manifest generate <path> [--api-version 68.0] [--include <Type:FullName>...] [--preset <name>...] [--no-forceignore] [--output <file>]
          force-sdr manifest parse <package.xml> [--preset <name>...]
          force-sdr convert <path> --format <metadata|source> [--output-dir <dir> | --output-zip <file> | --base64] [--api-version 68.0] [--include <Type:FullName>...] [--preset <name>...] [--no-forceignore]
          force-sdr client list --type <Type[:Folder]>... [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0] [--preset <name>...]
          force-sdr client deploy <path> [--check-only] [--rest] [--test-level <level>] [--run-tests <cls>...] [--ignore-warnings] [--no-rollback] [--include <Type:FullName>...] [--preset <name>...] [--no-forceignore] [--poll-interval-ms <ms>] [--timeout-seconds <sec>] [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]
          force-sdr client quick-deploy --validation-id <id> [--rest] [--poll-interval-ms <ms>] [--timeout-seconds <sec>] [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]
          force-sdr client cancel-deploy --deploy-id <id> [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]
          force-sdr client retrieve --output-dir <dir> [--source-path <path>] [--include <Type:FullName>...] [--format <source|metadata>] [--merge] [--preset <name>...] [--poll-interval-ms <ms>] [--timeout-seconds <sec>] [--instance-url <url>] [--access-token-env <VAR> | --access-token-stdin] [--api-version 68.0]
          force-sdr stdio

        Presets: decomposeCustomLabels (alias: decomposeCustomLabelsBeta2), decomposePermissionSet (alias: decomposePermissionSetBeta2)
        """);
}

file static class StdioSync
{
    public static readonly Lock StdoutLock = new();
}
