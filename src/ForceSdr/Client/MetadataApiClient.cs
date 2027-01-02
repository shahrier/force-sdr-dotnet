using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Xml;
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
    private const int MaxConcurrentListMetadataBatches = 4;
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

        cancellationToken.ThrowIfCancellationRequested();

        if (queries.Count <= MaxListMetadataQueriesPerCall)
        {
            return await _transport
                .InvokeAndParseAsync(
                    "listMetadata",
                    BuildListMetadataBody(queries, 0, queries.Count, effectiveVersion),
                    _defaultPollingOptions.MaxRetryableErrors,
                    ReadListMetadataResponseAsync,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        int batchCount = (queries.Count + MaxListMetadataQueriesPerCall - 1) / MaxListMetadataQueriesPerCall;
        var batchResults = new List<FileProperties>[batchCount];
        using var gate = new SemaphoreSlim(MaxConcurrentListMetadataBatches, MaxConcurrentListMetadataBatches);
        using var siblingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Exception? firstFailure = null;
        var tasks = new Task[batchCount];

        for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
        {
            int idx = batchIndex;
            int offset = idx * MaxListMetadataQueriesPerCall;
            int count = Math.Min(MaxListMetadataQueriesPerCall, queries.Count - offset);
            List<XElement> body = BuildListMetadataBody(queries, offset, count, effectiveVersion);

            tasks[idx] = Task.Run(async () =>
            {
                bool acquired = false;
                try
                {
                    await gate.WaitAsync(siblingCts.Token).ConfigureAwait(false);
                    acquired = true;
                    batchResults[idx] = await _transport
                        .InvokeAndParseAsync(
                            "listMetadata",
                            body,
                            _defaultPollingOptions.MaxRetryableErrors,
                            ReadListMetadataResponseAsync,
                            siblingCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (siblingCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    // Sibling batch already recorded the primary failure and triggered cancellation.
                }
                catch (Exception ex)
                {
                    if (Interlocked.CompareExchange(ref firstFailure, ex, null) is null)
                    {
                        try
                        {
                            await siblingCts.CancelAsync().ConfigureAwait(false);
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }
                }
                finally
                {
                    if (acquired)
                    {
                        gate.Release();
                    }
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (firstFailure is not null)
        {
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
        }

        cancellationToken.ThrowIfCancellationRequested();

        int totalCount = 0;
        foreach (List<FileProperties> batch in batchResults)
        {
            totalCount += batch.Count;
        }

        var results = new List<FileProperties>(totalCount);
        foreach (List<FileProperties> batch in batchResults)
        {
            results.AddRange(batch);
        }

        return results;
    }

    private static List<XElement> BuildListMetadataBody(
        IReadOnlyList<ListMetadataQuery> queries,
        int offset,
        int count,
        string effectiveVersion)
    {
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
        return body;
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

        return await _transport
            .InvokeAndParseAsync(
                "checkRetrieveStatus",
                body,
                _defaultPollingOptions.MaxRetryableErrors,
                ReadRetrieveStatusResponseAsync,
                cancellationToken)
            .ConfigureAwait(false);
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

    private static async Task<List<FileProperties>> ReadListMetadataResponseAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        var results = new List<FileProperties>();
        if (reader.IsEmptyElement)
        {
            return results;
        }

        int responseDepth = reader.Depth;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == responseDepth)
            {
                break;
            }

            if (reader.NodeType == XmlNodeType.Element
                && reader.Depth == responseDepth + 1
                && string.Equals(reader.LocalName, "result", StringComparison.Ordinal))
            {
                if (!MetadataSoapTransport.IsNilAttribute(reader) && !reader.IsEmptyElement)
                {
                    results.Add(await ReadFilePropertiesAsync(reader, cancellationToken).ConfigureAwait(false));
                }
                else if (!reader.IsEmptyElement)
                {
                    await SkipElementAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return results;
    }

    private static async Task<FileProperties> ReadFilePropertiesAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        string createdById = string.Empty;
        string createdByName = string.Empty;
        string createdDate = string.Empty;
        string fileName = string.Empty;
        string fullName = string.Empty;
        string id = string.Empty;
        string lastModifiedById = string.Empty;
        string lastModifiedByName = string.Empty;
        string lastModifiedDate = string.Empty;
        string? manageableState = null;
        string? namespacePrefix = null;
        string type = string.Empty;

        int depth = reader.Depth;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }

            if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
            {
                continue;
            }

            switch (reader.LocalName)
            {
                case "createdById": createdById = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "createdByName": createdByName = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "createdDate": createdDate = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "fileName": fileName = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "fullName": fullName = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "id": id = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "lastModifiedById": lastModifiedById = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "lastModifiedByName": lastModifiedByName = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "lastModifiedDate": lastModifiedDate = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "manageableState": manageableState = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false); break;
                case "namespacePrefix": namespacePrefix = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false); break;
                case "type": type = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                default: await SkipElementAsync(reader, cancellationToken).ConfigureAwait(false); break;
            }
        }

        return new FileProperties(
            CreatedById: createdById,
            CreatedByName: createdByName,
            CreatedDate: createdDate,
            FileName: fileName,
            FullName: fullName,
            Id: id,
            LastModifiedById: lastModifiedById,
            LastModifiedByName: lastModifiedByName,
            LastModifiedDate: lastModifiedDate,
            ManageableState: manageableState,
            NamespacePrefix: namespacePrefix,
            Type: type);
    }

    private static async Task<RetrieveStatus> ReadRetrieveStatusResponseAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        if (!reader.IsEmptyElement)
        {
            int responseDepth = reader.Depth;
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == responseDepth)
                {
                    break;
                }

                if (reader.NodeType == XmlNodeType.Element
                    && reader.Depth == responseDepth + 1
                    && string.Equals(reader.LocalName, "result", StringComparison.Ordinal))
                {
                    if (MetadataSoapTransport.IsNilAttribute(reader))
                    {
                        break;
                    }

                    return await ReadRetrieveStatusAsync(reader, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        throw new MetadataApiException("SOAP response is missing expected element 'result'.");
    }

    private static async Task<RetrieveStatus> ReadRetrieveStatusAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        string id = string.Empty;
        RequestStatus status = RequestStatus.Pending;
        bool success = false;
        bool done = false;
        string? errorMessage = null;
        string? errorStatusCode = null;
        var props = new List<FileProperties>();
        var messages = new List<RetrieveMessage>();
        string? zipBase64 = null;

        if (!reader.IsEmptyElement)
        {
            int depth = reader.Depth;
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }

                if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                {
                    continue;
                }

                switch (reader.LocalName)
                {
                    case "id": id = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                    case "status": status = ParseRequestStatus(await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false)); break;
                    case "success": success = ParseBool(await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false)); break;
                    case "done": done = ParseBool(await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false)); break;
                    case "errorMessage": errorMessage = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false); break;
                    case "errorStatusCode": errorStatusCode = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false); break;
                    case "fileProperties":
                        if (!MetadataSoapTransport.IsNilAttribute(reader) && !reader.IsEmptyElement)
                        {
                            props.Add(await ReadFilePropertiesAsync(reader, cancellationToken).ConfigureAwait(false));
                        }
                        else if (!reader.IsEmptyElement)
                        {
                            await SkipElementAsync(reader, cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "messages":
                        if (!MetadataSoapTransport.IsNilAttribute(reader) && !reader.IsEmptyElement)
                        {
                            messages.Add(await ReadRetrieveMessageAsync(reader, cancellationToken).ConfigureAwait(false));
                        }
                        else if (!reader.IsEmptyElement)
                        {
                            await SkipElementAsync(reader, cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "zipFile": zipBase64 = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false); break;
                    default: await SkipElementAsync(reader, cancellationToken).ConfigureAwait(false); break;
                }
            }
        }

        return new RetrieveStatus(
            Id: id,
            Status: status,
            Success: success,
            Done: done,
            ErrorMessage: errorMessage,
            ErrorStatusCode: errorStatusCode,
            FileProperties: props,
            Messages: messages,
            ZipBase64: zipBase64);
    }

    private static async Task<RetrieveMessage> ReadRetrieveMessageAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        string fileName = string.Empty;
        string problem = string.Empty;

        int depth = reader.Depth;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }

            if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
            {
                continue;
            }

            switch (reader.LocalName)
            {
                case "fileName": fileName = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                case "problem": problem = await ReadLeafElementValueAsync(reader, cancellationToken).ConfigureAwait(false) ?? string.Empty; break;
                default: await SkipElementAsync(reader, cancellationToken).ConfigureAwait(false); break;
            }
        }

        return new RetrieveMessage(fileName, problem);
    }

    private static async Task<string?> ReadLeafElementValueAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        bool isNil = MetadataSoapTransport.IsNilAttribute(reader);
        if (reader.IsEmptyElement)
        {
            return isNil ? null : string.Empty;
        }

        int leafDepth = reader.Depth;
        string? first = null;
        StringBuilder? sb = null;

        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == leafDepth)
            {
                break;
            }

            if (isNil)
            {
                continue;
            }

            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                string chunk = reader.Value;
                if (first is null)
                {
                    first = chunk;
                }
                else
                {
                    sb ??= new StringBuilder(first.Length + chunk.Length).Append(first);
                    sb.Append(chunk);
                }
            }
        }

        if (isNil)
        {
            return null;
        }

        return sb is not null ? sb.ToString() : (first ?? string.Empty);
    }

    private static async Task SkipElementAsync(XmlReader reader, CancellationToken cancellationToken)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        int depth = reader.Depth;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                return;
            }
        }
    }

    private static DeployStatus ParseDeployStatus(XElement el)
    {
        string id = string.Empty;
        RequestStatus status = RequestStatus.Pending;
        bool success = false;
        bool done = false;
        bool checkOnly = false;
        string createdBy = string.Empty;
        string createdByName = string.Empty;
        string createdDate = string.Empty;
        string? completedDate = null;
        string? lastModifiedDate = null;
        string? startDate = null;
        string? stateDetail = null;
        string? canceledBy = null;
        string? canceledByName = null;
        string? errorMessage = null;
        string? errorStatusCode = null;
        bool ignoreWarnings = false;
        bool rollbackOnError = false;
        bool runTestsEnabled = false;
        int numberComponentErrors = 0;
        int numberComponentsDeployed = 0;
        int numberComponentsTotal = 0;
        int numberTestErrors = 0;
        int numberTestsCompleted = 0;
        int numberTestsTotal = 0;
        DeployDetails? details = null;
        var notifications = new List<DeployNotification>();
        var extensions = new List<DeployExtensionResult>();

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "id": id = child.Value; break;
                case "status": status = ParseRequestStatus(child.Value); break;
                case "success": success = ParseBool(child.Value); break;
                case "done": done = ParseBool(child.Value); break;
                case "checkOnly": checkOnly = ParseBool(child.Value); break;
                case "createdBy": createdBy = child.Value; break;
                case "createdByName": createdByName = child.Value; break;
                case "createdDate": createdDate = child.Value; break;
                case "completedDate": completedDate = child.Value; break;
                case "lastModifiedDate": lastModifiedDate = child.Value; break;
                case "startDate": startDate = child.Value; break;
                case "stateDetail": stateDetail = child.Value; break;
                case "canceledBy": canceledBy = child.Value; break;
                case "canceledByName": canceledByName = child.Value; break;
                case "errorMessage": errorMessage = child.Value; break;
                case "errorStatusCode": errorStatusCode = child.Value; break;
                case "ignoreWarnings": ignoreWarnings = ParseBool(child.Value); break;
                case "rollbackOnError": rollbackOnError = ParseBool(child.Value); break;
                case "runTestsEnabled": runTestsEnabled = ParseBool(child.Value); break;
                case "numberComponentErrors": numberComponentErrors = ParseInt(child.Value); break;
                case "numberComponentsDeployed": numberComponentsDeployed = ParseInt(child.Value); break;
                case "numberComponentsTotal": numberComponentsTotal = ParseInt(child.Value); break;
                case "numberTestErrors": numberTestErrors = ParseInt(child.Value); break;
                case "numberTestsCompleted": numberTestsCompleted = ParseInt(child.Value); break;
                case "numberTestsTotal": numberTestsTotal = ParseInt(child.Value); break;
                case "details": details = ParseDeployDetails(child); break;
                case "notifications":
                    notifications.Add(new DeployNotification(
                        MessageCode: GetString(child, "messageCode") ?? string.Empty,
                        MessageText: GetString(child, "messageText") ?? string.Empty));
                    break;
                case "deployExtensionResults":
                    extensions.Add(new DeployExtensionResult(
                        Type: GetString(child, "type") ?? string.Empty,
                        Status: GetString(child, "status") ?? string.Empty,
                        Message: GetString(child, "message")));
                    break;
            }
        }

        return new DeployStatus(
            Id: id,
            Status: status,
            Success: success,
            Done: done,
            CheckOnly: checkOnly,
            CreatedBy: createdBy,
            CreatedByName: createdByName,
            CreatedDate: createdDate,
            CompletedDate: completedDate,
            LastModifiedDate: lastModifiedDate,
            StartDate: startDate,
            StateDetail: stateDetail,
            CanceledBy: canceledBy,
            CanceledByName: canceledByName,
            ErrorMessage: errorMessage,
            ErrorStatusCode: errorStatusCode,
            IgnoreWarnings: ignoreWarnings,
            RollbackOnError: rollbackOnError,
            RunTestsEnabled: runTestsEnabled,
            NumberComponentErrors: numberComponentErrors,
            NumberComponentsDeployed: numberComponentsDeployed,
            NumberComponentsTotal: numberComponentsTotal,
            NumberTestErrors: numberTestErrors,
            NumberTestsCompleted: numberTestsCompleted,
            NumberTestsTotal: numberTestsTotal,
            Details: details,
            Notifications: notifications,
            DeployExtensionResults: extensions);
    }

    private static DeployDetails ParseDeployDetails(XElement el)
    {
        var failures = new List<DeployMessage>();
        var successes = new List<DeployMessage>();
        RunTestResult? runTestResult = null;

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "componentFailures": failures.Add(ParseDeployMessage(child)); break;
                case "componentSuccesses": successes.Add(ParseDeployMessage(child)); break;
                case "runTestResult": runTestResult = ParseRunTestResult(child); break;
            }
        }

        return new DeployDetails(failures, successes, runTestResult);
    }

    private static DeployMessage ParseDeployMessage(XElement el)
    {
        bool changed = false;
        int? columnNumber = null;
        string? componentType = null;
        bool created = false;
        string createdDate = string.Empty;
        bool deleted = false;
        string fileName = string.Empty;
        string fullName = string.Empty;
        string? id = null;
        int? lineNumber = null;
        string? problem = null;
        string? problemType = null;
        bool success = false;

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "changed": changed = ParseBool(child.Value); break;
                case "columnNumber": columnNumber = ParseNullableInt(child.Value); break;
                case "componentType": componentType = child.Value; break;
                case "created": created = ParseBool(child.Value); break;
                case "createdDate": createdDate = child.Value; break;
                case "deleted": deleted = ParseBool(child.Value); break;
                case "fileName": fileName = child.Value; break;
                case "fullName": fullName = child.Value; break;
                case "id": id = child.Value; break;
                case "lineNumber": lineNumber = ParseNullableInt(child.Value); break;
                case "problem": problem = child.Value; break;
                case "problemType": problemType = child.Value; break;
                case "success": success = ParseBool(child.Value); break;
            }
        }

        return new DeployMessage(
            Changed: changed,
            ColumnNumber: columnNumber,
            ComponentType: componentType,
            Created: created,
            CreatedDate: createdDate,
            Deleted: deleted,
            FileName: fileName,
            FullName: fullName,
            Id: id,
            LineNumber: lineNumber,
            Problem: problem,
            ProblemType: problemType,
            Success: success);
    }

    private static RunTestResult ParseRunTestResult(XElement el)
    {
        string? apexLogId = null;
        var coverage = new List<CodeCoverageResult>();
        var coverageWarnings = new List<CodeCoverageWarning>();
        var failures = new List<RunTestFailure>();
        var flowCoverage = new List<FlowCoverageResult>();
        var flowWarnings = new List<FlowCoverageWarning>();
        int numFailures = 0;
        int numTestsRun = 0;
        var successes = new List<RunTestSuccess>();
        double totalTime = 0.0;

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "apexLogId": apexLogId = child.Value; break;
                case "numFailures": numFailures = ParseInt(child.Value); break;
                case "numTestsRun": numTestsRun = ParseInt(child.Value); break;
                case "totalTime": totalTime = ParseDouble(child.Value); break;
                case "codeCoverage":
                    coverage.Add(ParseCodeCoverage(child));
                    break;
                case "codeCoverageWarnings":
                    coverageWarnings.Add(new CodeCoverageWarning(
                        Id: GetString(child, "id") ?? string.Empty,
                        Message: GetString(child, "message") ?? string.Empty,
                        Name: GetString(child, "name"),
                        Namespace: GetString(child, "namespace")));
                    break;
                case "failures":
                    failures.Add(ParseRunTestFailure(child));
                    break;
                case "flowCoverage":
                    flowCoverage.Add(ParseFlowCoverage(child));
                    break;
                case "flowCoverageWarnings":
                    flowWarnings.Add(new FlowCoverageWarning(
                        FlowId: GetString(child, "flowId"),
                        FlowName: GetString(child, "flowName"),
                        FlowNamespace: GetString(child, "flowNamespace"),
                        Message: GetString(child, "message") ?? string.Empty));
                    break;
                case "successes":
                    successes.Add(ParseRunTestSuccess(child));
                    break;
            }
        }

        return new RunTestResult(
            ApexLogId: apexLogId,
            CodeCoverage: coverage,
            CodeCoverageWarnings: coverageWarnings,
            Failures: failures,
            FlowCoverage: flowCoverage,
            FlowCoverageWarnings: flowWarnings,
            NumFailures: numFailures,
            NumTestsRun: numTestsRun,
            Successes: successes,
            TotalTime: totalTime);
    }

    private static CodeCoverageResult ParseCodeCoverage(XElement el)
    {
        string id = string.Empty;
        var locations = new List<CodeLocation>();
        string name = string.Empty;
        string? ns = null;
        int numLocations = 0;
        int numLocationsNotCovered = 0;
        string type = string.Empty;

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "id": id = child.Value; break;
                case "name": name = child.Value; break;
                case "namespace": ns = child.Value; break;
                case "numLocations": numLocations = ParseInt(child.Value); break;
                case "numLocationsNotCovered": numLocationsNotCovered = ParseInt(child.Value); break;
                case "type": type = child.Value; break;
                case "locationsNotCovered":
                    int col = 0;
                    int line = 0;
                    int numExec = 0;
                    double time = 0.0;
                    foreach (XElement lc in child.Elements())
                    {
                        if (MetadataSoapTransport.IsNilElement(lc))
                        {
                            continue;
                        }

                        switch (lc.Name.LocalName)
                        {
                            case "column": col = ParseInt(lc.Value); break;
                            case "line": line = ParseInt(lc.Value); break;
                            case "numExecutions": numExec = ParseInt(lc.Value); break;
                            case "time": time = ParseDouble(lc.Value); break;
                        }
                    }

                    locations.Add(new CodeLocation(col, line, numExec, time));
                    break;
            }
        }

        return new CodeCoverageResult(id, locations, name, ns, numLocations, numLocationsNotCovered, type);
    }

    private static RunTestFailure ParseRunTestFailure(XElement el)
    {
        string id = string.Empty;
        string message = string.Empty;
        string? methodName = null;
        string name = string.Empty;
        string? ns = null;
        string packageName = string.Empty;
        bool? seeAllData = null;
        string? stackTrace = null;
        double time = 0.0;
        string type = string.Empty;

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "id": id = child.Value; break;
                case "message": message = child.Value; break;
                case "methodName": methodName = child.Value; break;
                case "name": name = child.Value; break;
                case "namespace": ns = child.Value; break;
                case "packageName": packageName = child.Value; break;
                case "seeAllData": seeAllData = ParseNullableBool(child.Value); break;
                case "stackTrace": stackTrace = child.Value; break;
                case "time": time = ParseDouble(child.Value); break;
                case "type": type = child.Value; break;
            }
        }

        return new RunTestFailure(id, message, methodName, name, ns, packageName, seeAllData, stackTrace, time, type);
    }

    private static FlowCoverageResult ParseFlowCoverage(XElement el)
    {
        var uncovered = new List<string>();
        string flowId = string.Empty;
        string flowName = string.Empty;
        string? flowNamespace = null;
        int numElements = 0;
        int numElementsNotCovered = 0;
        string processType = string.Empty;

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "elementsNotCovered": uncovered.Add(child.Value); break;
                case "flowId": flowId = child.Value; break;
                case "flowName": flowName = child.Value; break;
                case "flowNamespace": flowNamespace = child.Value; break;
                case "numElements": numElements = ParseInt(child.Value); break;
                case "numElementsNotCovered": numElementsNotCovered = ParseInt(child.Value); break;
                case "processType": processType = child.Value; break;
            }
        }

        return new FlowCoverageResult(uncovered, flowId, flowName, flowNamespace, numElements, numElementsNotCovered, processType);
    }

    private static RunTestSuccess ParseRunTestSuccess(XElement el)
    {
        string id = string.Empty;
        string methodName = string.Empty;
        string name = string.Empty;
        string? ns = null;
        bool? seeAllData = null;
        double time = 0.0;

        foreach (XElement child in el.Elements())
        {
            if (MetadataSoapTransport.IsNilElement(child))
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "id": id = child.Value; break;
                case "methodName": methodName = child.Value; break;
                case "name": name = child.Value; break;
                case "namespace": ns = child.Value; break;
                case "seeAllData": seeAllData = ParseNullableBool(child.Value); break;
                case "time": time = ParseDouble(child.Value); break;
            }
        }

        return new RunTestSuccess(id, methodName, name, ns, seeAllData, time);
    }

    private static bool ParseBool(string? value) =>
        bool.TryParse(value, out bool val) && val;

    private static bool? ParseNullableBool(string? value) =>
        bool.TryParse(value, out bool val) ? val : null;

    private static int ParseInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) ? val : 0;

    private static int? ParseNullableInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) ? val : null;

    private static double ParseDouble(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ? val : 0.0;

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

    private static string? GetString(XElement parent, string localName) => GetChild(parent, localName)?.Value;

    private static bool GetBool(XElement parent, string localName) =>
        ParseBool(GetString(parent, localName));
}
