using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Xml.Linq;
using ForceSdr.Collections;
using ForceSdr.Convert;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Client;

/// <summary>
/// Minimal, Native-AOT-safe Salesforce Metadata API SOAP client over <see cref="HttpClient"/>.
/// Implements <c>listMetadata</c>, <c>deploy</c>, <c>checkDeployStatus</c>, <c>cancelDeploy</c>,
/// <c>deployRecentValidation</c>, <c>retrieve</c>, and <c>checkRetrieveStatus</c>.
/// </summary>
public sealed class MetadataApiClient : IDisposable
{
    private const int MaxListMetadataQueriesPerCall = 3;
    private const double MinApiVersionForRunRelevantTests = 66.0;

    private static readonly XNamespace MetadataNs = MetadataSoapTransport.MetadataNs;

    private readonly IMetadataConnection _connection;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly RegistryAccess _registry;
    private readonly PollingOptions _defaultPollingOptions;
    private readonly MetadataSoapTransport _transport;
    private readonly MetadataRestTransport _restTransport;

    public MetadataApiClient(
        IMetadataConnection connection,
        HttpClient? httpClient = null,
        RegistryAccess? registry = null,
        PollingOptions? defaultPollingOptions = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _connection = connection;
        if (httpClient is null)
        {
            _httpClient = new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            });
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }

        _registry = registry ?? new RegistryAccess();
        _defaultPollingOptions = defaultPollingOptions ?? PollingOptions.Default;
        _transport = new MetadataSoapTransport(_connection, _httpClient);
        _restTransport = new MetadataRestTransport(_connection, _httpClient);
    }

    public async Task<IReadOnlyList<FileProperties>> ListMetadataAsync(
        IReadOnlyList<ListMetadataQuery> queries,
        string? asOfVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queries);

        if (queries.Count == 0)
        {
            return [];
        }

        string effectiveVersion = string.IsNullOrWhiteSpace(asOfVersion)
            ? _connection.ApiVersion
            : asOfVersion.Trim();

        var results = new List<FileProperties>();

        for (int offset = 0; offset < queries.Count; offset += MaxListMetadataQueriesPerCall)
        {
            int count = Math.Min(MaxListMetadataQueriesPerCall, queries.Count - offset);
            var body = new List<XElement>(count + 1);

            for (int i = 0; i < count; i++)
            {
                ListMetadataQuery q = queries[offset + i];
                var qElement = new XElement(MetadataNs + "queries");
                // WSDL sequence order: folder (optional), then type.
                if (!string.IsNullOrEmpty(q.Folder))
                {
                    qElement.Add(new XElement(MetadataNs + "folder", q.Folder));
                }

                qElement.Add(new XElement(MetadataNs + "type", q.Type));
                body.Add(qElement);
            }

            body.Add(new XElement(MetadataNs + "asOfVersion", effectiveVersion));

            XElement response = await _transport
                .InvokeAsync("listMetadata", body, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
                .ConfigureAwait(false);

            foreach (XElement resultEl in GetChildren(response, "result"))
            {
                if (!MetadataSoapTransport.IsNilElement(resultEl))
                {
                    results.Add(ParseFileProperties(resultEl));
                }
            }
        }

        return results;
    }

    public async Task<AsyncResult> StartDeployAsync(
        byte[] zipBytes,
        DeployOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zipBytes);

        if (zipBytes.Length == 0)
        {
            throw new ArgumentException("Deployment ZIP buffer must not be empty.", nameof(zipBytes));
        }

        if (options?.TestLevel == TestLevel.RunRelevantTests
            && MetadataSoapTransport.TryParseApiVersion(_connection.ApiVersion, out double numericVersion)
            && numericVersion < MinApiVersionForRunRelevantTests)
        {
            throw new MetadataApiException(
                $"TestLevel cannot be 'RunRelevantTests' unless API version is {MinApiVersionForRunRelevantTests:F1} or later");
        }

        if (options?.UseRest == true)
        {
            return await _restTransport
                .DeployZipAsync(zipBytes, options, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
                .ConfigureAwait(false);
        }

        var body = new List<XElement>(2)
        {
            new(MetadataNs + "ZipFile", System.Convert.ToBase64String(zipBytes))
        };

        if (options is not null)
        {
            body.Add(BuildDeployOptionsElement(options));
        }

        XElement response = await _transport
            .InvokeAsync("deploy", body, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
            .ConfigureAwait(false);

        XElement resultEl = GetRequiredChild(response, "result");
        return ParseAsyncResult(resultEl);
    }

    public async Task<DeployStatus> CheckDeployStatusAsync(
        string asyncProcessId,
        bool includeDetails = true,
        CancellationToken cancellationToken = default) =>
        await CheckDeployStatusAsync(asyncProcessId, includeDetails, useRest: false, cancellationToken).ConfigureAwait(false);

    public async Task<DeployStatus> CheckDeployStatusAsync(
        string asyncProcessId,
        bool includeDetails,
        bool useRest,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(asyncProcessId))
        {
            throw new ArgumentException("Deploy job ID must not be empty.", nameof(asyncProcessId));
        }

        if (useRest)
        {
            return await _restTransport
                .CheckDeployStatusAsync(asyncProcessId, includeDetails, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
                .ConfigureAwait(false);
        }

        XElement[] body =
        [
            new(MetadataNs + "asyncProcessId", asyncProcessId),
            new(MetadataNs + "includeDetails", includeDetails ? "true" : "false")
        ];

        XElement response = await _transport
            .InvokeAsync("checkDeployStatus", body, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
            .ConfigureAwait(false);

        return ParseDeployStatus(GetRequiredChild(response, "result"));
    }

    public async Task<CancelDeployResult> CancelDeployAsync(
        string asyncProcessId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(asyncProcessId))
        {
            throw new ArgumentException("Deploy job ID must not be empty.", nameof(asyncProcessId));
        }

        XElement[] body = [new(MetadataNs + "id", asyncProcessId)];
        XElement response = await _transport
            .InvokeAsync("cancelDeploy", body, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
            .ConfigureAwait(false);

        XElement resultEl = GetRequiredChild(response, "result");
        return new CancelDeployResult(
            Id: GetString(resultEl, "id") ?? asyncProcessId,
            Done: GetBool(resultEl, "done"));
    }

    public async Task<string> DeployRecentValidationAsync(
        string validationId,
        CancellationToken cancellationToken = default) =>
        await DeployRecentValidationAsync(validationId, useRest: false, cancellationToken).ConfigureAwait(false);

    public async Task<string> DeployRecentValidationAsync(
        string validationId,
        bool useRest,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(validationId))
        {
            throw new ArgumentException("Validation ID must not be empty.", nameof(validationId));
        }

        if (useRest)
        {
            return await _restTransport
                .DeployRecentValidationAsync(validationId, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
                .ConfigureAwait(false);
        }

        XElement[] body = [new(MetadataNs + "validationId", validationId)];
        XElement response = await _transport
            .InvokeAsync("deployRecentValidation", body, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
            .ConfigureAwait(false);

        XElement resultEl = GetRequiredChild(response, "result");
        return resultEl.Value;
    }

    public async Task<DeployOperationResult> DeployAsync(
        ComponentSet components,
        DeployOptions? options = null,
        IProgress<DeployStatus>? progress = null,
        PollingOptions? polling = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(components);

        var converter = new MetadataConverter(_registry);
        ConvertResult converted = converter.Convert(
            components,
            MetadataFormat.Metadata,
            new ConvertOutputOptions { Type = ConvertOutputType.Zip });

        if (converted.ZipBuffer is null)
        {
            throw new MetadataApiException("Zip buffer was not created during conversion.");
        }

        DeployStatus status = await DeployZipCoreAsync(converted.ZipBuffer, options, progress, polling, cancellationToken)
            .ConfigureAwait(false);
        return new DeployOperationResult(status, components, converted.ZipBuffer.Length, converted.ZipFileCount);
    }

    public async Task<DeployOperationResult> DeployAsync(
        byte[] zipBytes,
        DeployOptions? options = null,
        IProgress<DeployStatus>? progress = null,
        PollingOptions? polling = null,
        CancellationToken cancellationToken = default)
    {
        DeployStatus status = await DeployZipCoreAsync(zipBytes, options, progress, polling, cancellationToken)
            .ConfigureAwait(false);
        return new DeployOperationResult(status, Components: null, zipBytes.Length, ZipFileCount: null);
    }

    public async Task<AsyncResult> StartRetrieveAsync(
        RetrieveRequestOptions request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string apiVersion = string.IsNullOrWhiteSpace(request.ApiVersion)
            ? _connection.ApiVersion
            : request.ApiVersion.Trim();

        // WSDL sequence order: apiVersion, packageNames, rootTypesWithDependencies, singlePackage, specificFiles, unpackaged.
        var reqEl = new XElement(MetadataNs + "request",
            new XElement(MetadataNs + "apiVersion", apiVersion));

        if (request.PackageNames is not null)
        {
            foreach (string pkg in request.PackageNames)
            {
                reqEl.Add(new XElement(MetadataNs + "packageNames", pkg));
            }
        }

        if (request.RootTypesWithDependencies is not null)
        {
            foreach (string rootType in request.RootTypesWithDependencies)
            {
                reqEl.Add(new XElement(MetadataNs + "rootTypesWithDependencies", rootType));
            }
        }

        reqEl.Add(new XElement(MetadataNs + "singlePackage", request.SinglePackage ? "true" : "false"));

        if (request.SpecificFiles is not null)
        {
            foreach (string specificFile in request.SpecificFiles)
            {
                reqEl.Add(new XElement(MetadataNs + "specificFiles", specificFile));
            }
        }

        if (request.Unpackaged is not null)
        {
            var unpackagedEl = new XElement(MetadataNs + "unpackaged");
            foreach (PackageTypeMembers typeMembers in request.Unpackaged.Types)
            {
                var typesEl = new XElement(MetadataNs + "types");
                foreach (string member in typeMembers.Members)
                {
                    typesEl.Add(new XElement(MetadataNs + "members", member));
                }

                typesEl.Add(new XElement(MetadataNs + "name", typeMembers.Name));
                unpackagedEl.Add(typesEl);
            }

            unpackagedEl.Add(new XElement(MetadataNs + "version", request.Unpackaged.Version));
            reqEl.Add(unpackagedEl);
        }

        XElement response = await _transport
            .InvokeAsync("retrieve", [reqEl], _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
            .ConfigureAwait(false);

        return ParseAsyncResult(GetRequiredChild(response, "result"));
    }

    public async Task<RetrieveStatus> CheckRetrieveStatusAsync(
        string asyncProcessId,
        bool includeZip = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(asyncProcessId))
        {
            throw new ArgumentException("Retrieve job ID must not be empty.", nameof(asyncProcessId));
        }

        XElement[] body =
        [
            new(MetadataNs + "asyncProcessId", asyncProcessId),
            new(MetadataNs + "includeZip", includeZip ? "true" : "false")
        ];

        XElement response = await _transport
            .InvokeAsync("checkRetrieveStatus", body, _defaultPollingOptions.MaxRetryableErrors, cancellationToken)
            .ConfigureAwait(false);

        return ParseRetrieveStatus(GetRequiredChild(response, "result"));
    }

    public async Task<RetrieveOperationResult> RetrieveAsync(
        RetrieveRequestOptions request,
        IProgress<RetrieveStatus>? progress = null,
        PollingOptions? polling = null,
        CancellationToken cancellationToken = default)
    {
        PollingOptions effectivePolling = polling ?? _defaultPollingOptions;
        AsyncResult started = await StartRetrieveAsync(request, cancellationToken).ConfigureAwait(false);

        DateTimeOffset deadline = DateTimeOffset.UtcNow + effectivePolling.Timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            RetrieveStatus status = await CheckRetrieveStatusAsync(started.Id, includeZip: true, cancellationToken)
                .ConfigureAwait(false);
            progress?.Report(status);

            if (status.Done)
            {
                byte[]? zipBytes = string.IsNullOrEmpty(status.ZipBase64)
                    ? null
                    : System.Convert.FromBase64String(status.ZipBase64);
                return new RetrieveOperationResult(status, zipBytes);
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new MetadataApiException(
                    $"Retrieve polling timed out after {effectivePolling.Timeout}. Process Id = {started.Id}");
            }

            await Task.Delay(effectivePolling.PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<RetrieveOperationResult> RetrieveAsync(
        ComponentSet components,
        bool singlePackage = true,
        IProgress<RetrieveStatus>? progress = null,
        PollingOptions? polling = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(components);

        PackageManifest manifest = components.GetManifestObject();
        var options = new RetrieveRequestOptions
        {
            ApiVersion = components.ResolveApiVersion(),
            SinglePackage = singlePackage,
            Unpackaged = manifest
        };
        return RetrieveAsync(options, progress, polling, cancellationToken);
    }

    public async Task<RetrieveOperationResult> RetrieveToDirectoryAsync(
        ComponentSet components,
        string outputDirectory,
        MetadataFormat format = MetadataFormat.Source,
        IProgress<RetrieveStatus>? progress = null,
        PollingOptions? polling = null,
        CancellationToken cancellationToken = default,
        bool merge = false)
    {
        ArgumentNullException.ThrowIfNull(components);

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Output directory must not be empty.", nameof(outputDirectory));
        }

        RetrieveOperationResult retrieved = await RetrieveAsync(
            components,
            singlePackage: false,
            progress,
            polling,
            cancellationToken).ConfigureAwait(false);

        string fullOut = Path.GetFullPath(outputDirectory);
        if (retrieved.ZipBytes is null || retrieved.ZipBytes.Length == 0)
        {
            return retrieved with
            {
                OutputDirectory = fullOut,
                WrittenFiles = [],
                RetrievedComponents = new ComponentSet(_registry),
                LocalComponents = components
            };
        }

        IReadOnlyList<string> written;
        ComponentSet? resolvedRetrieved = null;
        if (format == MetadataFormat.Source)
        {
            written = ExtractAndConvertToSource(retrieved.ZipBytes, fullOut, merge ? components : null);
            List<string> existingPaths = written
                .Select(p => Path.IsPathRooted(p) ? p : Path.Combine(fullOut, p.Replace('/', Path.DirectorySeparatorChar)))
                .Where(p => File.Exists(p) || Directory.Exists(p))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            resolvedRetrieved = existingPaths.Count > 0
                ? ComponentSet.FromSource(new FromSourceOptions
                {
                    FsPaths = existingPaths,
                    Registry = _registry,
                    UseFsForceIgnore = false
                })
                : new ComponentSet(_registry);
        }
        else
        {
            written = ExtractMetadataZipSafely(retrieved.ZipBytes, fullOut);
        }

        return retrieved with
        {
            OutputDirectory = fullOut,
            WrittenFiles = written,
            RetrievedComponents = resolvedRetrieved,
            LocalComponents = components
        };
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<DeployStatus> DeployZipCoreAsync(
        byte[] zipBytes,
        DeployOptions? options,
        IProgress<DeployStatus>? progress,
        PollingOptions? polling,
        CancellationToken cancellationToken)
    {
        PollingOptions effectivePolling = polling ?? _defaultPollingOptions;
        bool useRest = options?.UseRest ?? false;
        AsyncResult started = await StartDeployAsync(zipBytes, options, cancellationToken).ConfigureAwait(false);

        DateTimeOffset deadline = DateTimeOffset.UtcNow + effectivePolling.Timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            DeployStatus status = await CheckDeployStatusAsync(started.Id, includeDetails: true, useRest, cancellationToken)
                .ConfigureAwait(false);
            progress?.Report(status);

            if (status.Done)
            {
                return status;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new MetadataApiException(
                    $"Deploy polling timed out after {effectivePolling.Timeout}. Process Id = {started.Id}");
            }

            await Task.Delay(effectivePolling.PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private IReadOnlyList<string> ExtractAndConvertToSource(
        byte[] zipBytes,
        string outputDirectory,
        ComponentSet? mergeWith)
    {
        using var ms = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        bool hasUnpackagedRoot = archive.Entries.Any(e =>
            e.FullName.Replace('\\', '/').StartsWith("unpackaged/", StringComparison.Ordinal));
        string rootPath = hasUnpackagedRoot ? "unpackaged" : ".";

        var zipTree = new ZipTreeContainer(archive);
        ComponentSet retrievedSet = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = [rootPath],
            Tree = zipTree,
            Registry = _registry,
            UseFsForceIgnore = false
        });

        var converter = new MetadataConverter(_registry);
        ConvertOutputOptions outputOptions = mergeWith is not null
            ? new ConvertOutputOptions
            {
                Type = ConvertOutputType.Merge,
                OutputDirectory = outputDirectory,
                DefaultDirectory = outputDirectory,
                MergeWith = mergeWith
            }
            : new ConvertOutputOptions
            {
                Type = ConvertOutputType.Directory,
                OutputDirectory = outputDirectory,
                GenUniqueDir = false
            };

        ConvertResult result = converter.Convert(retrievedSet, MetadataFormat.Source, outputOptions);
        return result.WrittenFiles;
    }

    private static IReadOnlyList<string> ExtractMetadataZipSafely(byte[] zipBytes, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        string rootFull = Path.GetFullPath(outputDirectory);
        string rootPrefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var written = new List<string>();

        using var ms = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string normalized = entry.FullName.Replace('\\', '/');
            if (normalized.EndsWith('/'))
            {
                continue;
            }

            if (normalized.Contains('\0', StringComparison.Ordinal)
                || normalized.StartsWith('/')
                || normalized.Contains(':', StringComparison.Ordinal)
                || normalized.Split('/').Any(s => s == ".."))
            {
                throw new ConversionException(
                    $"Entry '{entry.FullName}' resolves to a location outside the extraction directory.");
            }

            string destPath = Path.GetFullPath(
                Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));

            if (!destPath.StartsWith(rootPrefix, StringComparison.Ordinal))
            {
                throw new ConversionException(
                    $"Entry '{entry.FullName}' resolves to a location outside the extraction directory.");
            }

            string? parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            using Stream src = entry.Open();
            using FileStream dst = File.Create(destPath);
            src.CopyTo(dst);
            written.Add(normalized);
        }

        return written;
    }

    private static XElement BuildDeployOptionsElement(DeployOptions options)
    {
        // WSDL sequence order (strictly alphabetical):
        // allowMissingFiles, autoUpdatePackage, checkOnly, ignoreWarnings, performRetrieve,
        // purgeOnDelete, rollbackOnError, runTests, singlePackage, testLevel.
        var el = new XElement(MetadataNs + "DeployOptions");

        AddBoolOption(el, "allowMissingFiles", options.AllowMissingFiles);
        AddBoolOption(el, "autoUpdatePackage", options.AutoUpdatePackage);
        AddBoolOption(el, "checkOnly", options.CheckOnly);
        AddBoolOption(el, "ignoreWarnings", options.IgnoreWarnings);
        AddBoolOption(el, "performRetrieve", options.PerformRetrieve);
        AddBoolOption(el, "purgeOnDelete", options.PurgeOnDelete);
        AddBoolOption(el, "rollbackOnError", options.RollbackOnError);

        if (options.RunTests is not null)
        {
            foreach (string testClass in options.RunTests)
            {
                el.Add(new XElement(MetadataNs + "runTests", testClass));
            }
        }

        AddBoolOption(el, "singlePackage", options.SinglePackage);

        if (options.TestLevel is { } testLevel)
        {
            el.Add(new XElement(MetadataNs + "testLevel", testLevel.ToString()));
        }

        return el;
    }

    private static void AddBoolOption(XElement parent, string name, bool? value)
    {
        if (value.HasValue)
        {
            parent.Add(new XElement(MetadataNs + name, value.Value ? "true" : "false"));
        }
    }

    private static AsyncResult ParseAsyncResult(XElement el) =>
        new(
            Id: GetString(el, "id") ?? string.Empty,
            Done: GetBool(el, "done"),
            State: GetString(el, "state") ?? string.Empty,
            Message: GetString(el, "message"),
            StatusCode: GetString(el, "statusCode"));

    private static FileProperties ParseFileProperties(XElement el) =>
        new(
            CreatedById: GetString(el, "createdById") ?? string.Empty,
            CreatedByName: GetString(el, "createdByName") ?? string.Empty,
            CreatedDate: GetString(el, "createdDate") ?? string.Empty,
            FileName: GetString(el, "fileName") ?? string.Empty,
            FullName: GetString(el, "fullName") ?? string.Empty,
            Id: GetString(el, "id") ?? string.Empty,
            LastModifiedById: GetString(el, "lastModifiedById") ?? string.Empty,
            LastModifiedByName: GetString(el, "lastModifiedByName") ?? string.Empty,
            LastModifiedDate: GetString(el, "lastModifiedDate") ?? string.Empty,
            ManageableState: GetString(el, "manageableState"),
            NamespacePrefix: GetString(el, "namespacePrefix"),
            Type: GetString(el, "type") ?? string.Empty);

    private static DeployStatus ParseDeployStatus(XElement el)
    {
        XElement? detailsEl = GetChild(el, "details");
        DeployDetails? details = detailsEl is null ? null : ParseDeployDetails(detailsEl);

        var notifications = GetChildren(el, "notifications")
            .Where(n => !MetadataSoapTransport.IsNilElement(n))
            .Select(n => new DeployNotification(
                MessageCode: GetString(n, "messageCode") ?? string.Empty,
                MessageText: GetString(n, "messageText") ?? string.Empty))
            .ToList();

        var extensions = GetChildren(el, "deployExtensionResults")
            .Where(x => !MetadataSoapTransport.IsNilElement(x))
            .Select(x => new DeployExtensionResult(
                Type: GetString(x, "type") ?? string.Empty,
                Status: GetString(x, "status") ?? string.Empty,
                Message: GetString(x, "message")))
            .ToList();

        return new DeployStatus(
            Id: GetString(el, "id") ?? string.Empty,
            Status: ParseRequestStatus(GetString(el, "status")),
            Success: GetBool(el, "success"),
            Done: GetBool(el, "done"),
            CheckOnly: GetBool(el, "checkOnly"),
            CreatedBy: GetString(el, "createdBy") ?? string.Empty,
            CreatedByName: GetString(el, "createdByName") ?? string.Empty,
            CreatedDate: GetString(el, "createdDate") ?? string.Empty,
            CompletedDate: GetString(el, "completedDate"),
            LastModifiedDate: GetString(el, "lastModifiedDate"),
            StartDate: GetString(el, "startDate"),
            StateDetail: GetString(el, "stateDetail"),
            CanceledBy: GetString(el, "canceledBy"),
            CanceledByName: GetString(el, "canceledByName"),
            ErrorMessage: GetString(el, "errorMessage"),
            ErrorStatusCode: GetString(el, "errorStatusCode"),
            IgnoreWarnings: GetBool(el, "ignoreWarnings"),
            RollbackOnError: GetBool(el, "rollbackOnError"),
            RunTestsEnabled: GetBool(el, "runTestsEnabled"),
            NumberComponentErrors: GetInt(el, "numberComponentErrors"),
            NumberComponentsDeployed: GetInt(el, "numberComponentsDeployed"),
            NumberComponentsTotal: GetInt(el, "numberComponentsTotal"),
            NumberTestErrors: GetInt(el, "numberTestErrors"),
            NumberTestsCompleted: GetInt(el, "numberTestsCompleted"),
            NumberTestsTotal: GetInt(el, "numberTestsTotal"),
            Details: details,
            Notifications: notifications,
            DeployExtensionResults: extensions);
    }

    private static DeployDetails ParseDeployDetails(XElement el)
    {
        var failures = GetChildren(el, "componentFailures")
            .Where(m => !MetadataSoapTransport.IsNilElement(m))
            .Select(ParseDeployMessage)
            .ToList();

        var successes = GetChildren(el, "componentSuccesses")
            .Where(m => !MetadataSoapTransport.IsNilElement(m))
            .Select(ParseDeployMessage)
            .ToList();

        XElement? runTestEl = GetChild(el, "runTestResult");
        RunTestResult? runTestResult = runTestEl is null ? null : ParseRunTestResult(runTestEl);

        return new DeployDetails(failures, successes, runTestResult);
    }

    private static DeployMessage ParseDeployMessage(XElement el) =>
        new(
            Changed: GetBool(el, "changed"),
            ColumnNumber: GetNullableInt(el, "columnNumber"),
            ComponentType: GetString(el, "componentType"),
            Created: GetBool(el, "created"),
            CreatedDate: GetString(el, "createdDate") ?? string.Empty,
            Deleted: GetBool(el, "deleted"),
            FileName: GetString(el, "fileName") ?? string.Empty,
            FullName: GetString(el, "fullName") ?? string.Empty,
            Id: GetString(el, "id"),
            LineNumber: GetNullableInt(el, "lineNumber"),
            Problem: GetString(el, "problem"),
            ProblemType: GetString(el, "problemType"),
            Success: GetBool(el, "success"));

    private static RunTestResult ParseRunTestResult(XElement el)
    {
        var coverage = GetChildren(el, "codeCoverage")
            .Where(c => !MetadataSoapTransport.IsNilElement(c))
            .Select(c => new CodeCoverageResult(
                Id: GetString(c, "id") ?? string.Empty,
                LocationsNotCovered: GetChildren(c, "locationsNotCovered")
                    .Where(l => !MetadataSoapTransport.IsNilElement(l))
                    .Select(l => new CodeLocation(
                        Column: GetInt(l, "column"),
                        Line: GetInt(l, "line"),
                        NumExecutions: GetInt(l, "numExecutions"),
                        Time: GetDouble(l, "time")))
                    .ToList(),
                Name: GetString(c, "name") ?? string.Empty,
                Namespace: GetString(c, "namespace"),
                NumLocations: GetInt(c, "numLocations"),
                NumLocationsNotCovered: GetInt(c, "numLocationsNotCovered"),
                Type: GetString(c, "type") ?? string.Empty))
            .ToList();

        var coverageWarnings = GetChildren(el, "codeCoverageWarnings")
            .Where(w => !MetadataSoapTransport.IsNilElement(w))
            .Select(w => new CodeCoverageWarning(
                Id: GetString(w, "id") ?? string.Empty,
                Message: GetString(w, "message") ?? string.Empty,
                Name: GetString(w, "name"),
                Namespace: GetString(w, "namespace")))
            .ToList();

        var failures = GetChildren(el, "failures")
            .Where(f => !MetadataSoapTransport.IsNilElement(f))
            .Select(f => new RunTestFailure(
                Id: GetString(f, "id") ?? string.Empty,
                Message: GetString(f, "message") ?? string.Empty,
                MethodName: GetString(f, "methodName"),
                Name: GetString(f, "name") ?? string.Empty,
                Namespace: GetString(f, "namespace"),
                PackageName: GetString(f, "packageName") ?? string.Empty,
                SeeAllData: GetNullableBool(f, "seeAllData"),
                StackTrace: GetString(f, "stackTrace"),
                Time: GetDouble(f, "time"),
                Type: GetString(f, "type") ?? string.Empty))
            .ToList();

        var flowCoverage = GetChildren(el, "flowCoverage")
            .Where(f => !MetadataSoapTransport.IsNilElement(f))
            .Select(f => new FlowCoverageResult(
                ElementsNotCovered: GetChildren(f, "elementsNotCovered")
                    .Where(e => !MetadataSoapTransport.IsNilElement(e))
                    .Select(e => e.Value)
                    .ToList(),
                FlowId: GetString(f, "flowId") ?? string.Empty,
                FlowName: GetString(f, "flowName") ?? string.Empty,
                FlowNamespace: GetString(f, "flowNamespace"),
                NumElements: GetInt(f, "numElements"),
                NumElementsNotCovered: GetInt(f, "numElementsNotCovered"),
                ProcessType: GetString(f, "processType") ?? string.Empty))
            .ToList();

        var flowWarnings = GetChildren(el, "flowCoverageWarnings")
            .Where(w => !MetadataSoapTransport.IsNilElement(w))
            .Select(w => new FlowCoverageWarning(
                FlowId: GetString(w, "flowId"),
                FlowName: GetString(w, "flowName"),
                FlowNamespace: GetString(w, "flowNamespace"),
                Message: GetString(w, "message") ?? string.Empty))
            .ToList();

        var successes = GetChildren(el, "successes")
            .Where(s => !MetadataSoapTransport.IsNilElement(s))
            .Select(s => new RunTestSuccess(
                Id: GetString(s, "id") ?? string.Empty,
                MethodName: GetString(s, "methodName") ?? string.Empty,
                Name: GetString(s, "name") ?? string.Empty,
                Namespace: GetString(s, "namespace"),
                SeeAllData: GetNullableBool(s, "seeAllData"),
                Time: GetDouble(s, "time")))
            .ToList();

        return new RunTestResult(
            ApexLogId: GetString(el, "apexLogId"),
            CodeCoverage: coverage,
            CodeCoverageWarnings: coverageWarnings,
            Failures: failures,
            FlowCoverage: flowCoverage,
            FlowCoverageWarnings: flowWarnings,
            NumFailures: GetInt(el, "numFailures"),
            NumTestsRun: GetInt(el, "numTestsRun"),
            Successes: successes,
            TotalTime: GetDouble(el, "totalTime"));
    }

    private static RetrieveStatus ParseRetrieveStatus(XElement el)
    {
        var props = GetChildren(el, "fileProperties")
            .Where(p => !MetadataSoapTransport.IsNilElement(p))
            .Select(ParseFileProperties)
            .ToList();

        var messages = GetChildren(el, "messages")
            .Where(m => !MetadataSoapTransport.IsNilElement(m))
            .Select(m => new RetrieveMessage(
                FileName: GetString(m, "fileName") ?? string.Empty,
                Problem: GetString(m, "problem") ?? string.Empty))
            .ToList();

        return new RetrieveStatus(
            Id: GetString(el, "id") ?? string.Empty,
            Status: ParseRequestStatus(GetString(el, "status")),
            Success: GetBool(el, "success"),
            Done: GetBool(el, "done"),
            ErrorMessage: GetString(el, "errorMessage"),
            ErrorStatusCode: GetString(el, "errorStatusCode"),
            FileProperties: props,
            Messages: messages,
            ZipBase64: GetString(el, "zipFile"));
    }

    private static RequestStatus ParseRequestStatus(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out RequestStatus parsed)
            ? parsed
            : RequestStatus.Pending;

    private static XElement? GetChild(XElement parent, string localName)
    {
        XElement? el = parent.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal));
        return el is null || MetadataSoapTransport.IsNilElement(el) ? null : el;
    }

    private static XElement GetRequiredChild(XElement parent, string localName) =>
        GetChild(parent, localName)
            ?? throw new MetadataApiException($"SOAP response is missing expected element '{localName}'.");

    private static IEnumerable<XElement> GetChildren(XElement parent, string localName) =>
        parent.Elements().Where(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal));

    private static string? GetString(XElement parent, string localName) => GetChild(parent, localName)?.Value;

    private static bool GetBool(XElement parent, string localName) =>
        bool.TryParse(GetString(parent, localName), out bool val) && val;

    private static bool? GetNullableBool(XElement parent, string localName) =>
        bool.TryParse(GetString(parent, localName), out bool val) ? val : null;

    private static int GetInt(XElement parent, string localName) =>
        int.TryParse(GetString(parent, localName), NumberStyles.Integer, CultureInfo.InvariantCulture, out int val)
            ? val
            : 0;

    private static int? GetNullableInt(XElement parent, string localName) =>
        int.TryParse(GetString(parent, localName), NumberStyles.Integer, CultureInfo.InvariantCulture, out int val)
            ? val
            : null;

    private static double GetDouble(XElement parent, string localName) =>
        double.TryParse(GetString(parent, localName), NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
            ? val
            : 0.0;
}
