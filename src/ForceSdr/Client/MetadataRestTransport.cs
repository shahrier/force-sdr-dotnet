using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ForceSdr.Client;

/// <summary>
/// Minimal REST Metadata API transport for multipart deploys, status polling, and quick deploys.
/// Uses pure BCL <see cref="HttpClient"/> + <see cref="System.Text.Json"/> source generation (Native-AOT safe).
/// </summary>
internal sealed class MetadataRestTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IMetadataConnection _connection;
    private readonly HttpClient _httpClient;

    public MetadataRestTransport(IMetadataConnection connection, HttpClient httpClient)
    {
        _connection = connection;
        _httpClient = httpClient;
    }

    public async Task<AsyncResult> DeployZipAsync(
        byte[] zipBytes,
        DeployOptions options,
        int maxRetryableErrors,
        CancellationToken cancellationToken)
    {
        string url = BuildDeployRequestUrl();
        var payload = new RestDeployRequestPayload(new RestDeployOptionsDto(
            AllowMissingFiles: options.AllowMissingFiles,
            AutoUpdatePackage: options.AutoUpdatePackage,
            CheckOnly: options.CheckOnly,
            IgnoreWarnings: options.IgnoreWarnings,
            PerformRetrieve: options.PerformRetrieve,
            PurgeOnDelete: options.PurgeOnDelete,
            RollbackOnError: options.RollbackOnError,
            RunTests: options.RunTests,
            SinglePackage: options.SinglePackage,
            TestLevel: options.TestLevel?.ToString()));

        string jsonOptions = JsonSerializer.Serialize(payload, ClientJsonContext.Default.RestDeployRequestPayload);

        string responseBody = await SendWithRetryAsync(
            () =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, url);
                var form = new MultipartFormDataContent();
                var jsonPart = new StringContent(jsonOptions, Utf8NoBom, "application/json");
                form.Add(jsonPart, "entity_content");

                var filePart = new ByteArrayContent(zipBytes);
                filePart.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
                form.Add(filePart, "file", "package.xml");

                req.Content = form;
                return req;
            },
            maxRetryableErrors,
            cancellationToken).ConfigureAwait(false);

        using JsonDocument doc = ParseJsonDocument(responseBody);
        JsonElement root = doc.RootElement;
        string id = GetString(root, "id") ?? string.Empty;
        bool done = GetBool(root, "done");
        string state = GetString(root, "state") ?? GetString(root, "status") ?? "Queued";
        return new AsyncResult(id, done, state, GetString(root, "message"), GetString(root, "statusCode"));
    }

    public async Task<DeployStatus> CheckDeployStatusAsync(
        string asyncProcessId,
        bool includeDetails,
        int maxRetryableErrors,
        CancellationToken cancellationToken)
    {
        string query = includeDetails ? "?includeDetails=true" : string.Empty;
        string url = $"{BuildDeployRequestUrl()}/{Uri.EscapeDataString(asyncProcessId)}{query}";

        string responseBody = await SendWithRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Get, url),
            maxRetryableErrors,
            cancellationToken).ConfigureAwait(false);

        using JsonDocument doc = ParseJsonDocument(responseBody);
        JsonElement deployResult = doc.RootElement.TryGetProperty("deployResult", out JsonElement inner)
            && inner.ValueKind == JsonValueKind.Object
            ? inner
            : doc.RootElement;

        return ParseDeployStatus(deployResult);
    }

    public async Task<string> DeployRecentValidationAsync(
        string validationId,
        int maxRetryableErrors,
        CancellationToken cancellationToken)
    {
        string url = BuildDeployRequestUrl();
        string body = JsonSerializer.Serialize(
            new RestQuickDeployRequestDto(validationId),
            ClientJsonContext.Default.RestQuickDeployRequestDto);

        string responseBody = await SendWithRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Utf8NoBom, "application/json")
            },
            maxRetryableErrors,
            cancellationToken).ConfigureAwait(false);

        RestAsyncResultDto? parsed = JsonSerializer.Deserialize(responseBody, ClientJsonContext.Default.RestAsyncResultDto);
        return parsed?.Id
            ?? throw new MetadataApiException("REST deployRecentValidation response is missing 'id'.");
    }

    private string BuildDeployRequestUrl() =>
        $"{_connection.InstanceUrl.AbsoluteUri.TrimEnd('/')}/services/data/v{_connection.ApiVersion}/metadata/deployRequest";

    private async Task<string> SendWithRetryAsync(
        Func<HttpRequestMessage> requestFactory,
        int maxRetryableErrors,
        CancellationToken cancellationToken)
    {
        string accessToken = await _connection.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        int maxAttempts = Math.Max(0, maxRetryableErrors) + 1;
        Exception? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using HttpRequestMessage request = requestFactory();
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                if (!string.IsNullOrEmpty(_connection.CallOptionsClient))
                {
                    request.Headers.TryAddWithoutValidation("Sforce-Call-Options", $"client={_connection.CallOptionsClient}");
                }

                using HttpResponseMessage response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                    .ConfigureAwait(false);

                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (IsRetryableStatusCode(response.StatusCode) && attempt < maxAttempts)
                {
                    lastError = new MetadataApiException(
                        $"Metadata API REST request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                        statusCode: response.StatusCode);
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if ((int)response.StatusCode >= 400)
                {
                    throw BuildRestErrorException(response.StatusCode, body, accessToken);
                }

                return body;
            }
            catch (HttpRequestException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested && attempt < maxAttempts)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        string lastMsg = RedactToken(lastError?.Message ?? "Unknown transport error.", accessToken);
        throw new MetadataApiException(
            $"Exceeded maximum of {maxRetryableErrors} consecutive retryable errors. Last error: {lastMsg}",
            innerException: lastError);
    }

    private static MetadataApiException BuildRestErrorException(HttpStatusCode statusCode, string body, string accessToken)
    {
        try
        {
            RestErrorItemDto[]? errors = JsonSerializer.Deserialize(body, ClientJsonContext.Default.RestErrorItemDtoArray);
            if (errors is { Length: > 0 })
            {
                string code = RedactToken(errors[0].ErrorCode, accessToken);
                string message = RedactToken(errors[0].Message, accessToken);
                return new MetadataApiException(
                    string.IsNullOrEmpty(code)
                        ? $"Metadata API REST request failed: {message}"
                        : $"Metadata API REST request failed: [{code}] {message}",
                    faultCode: code,
                    faultString: message,
                    statusCode: statusCode);
            }
        }
        catch (JsonException)
        {
            // Fall through to generic error message.
        }

        string safeBody = RedactToken(body, accessToken);
        return new MetadataApiException(
            $"Metadata API REST request failed with HTTP {(int)statusCode}: {safeBody}",
            statusCode: statusCode);
    }

    private static JsonDocument ParseJsonDocument(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new MetadataApiException($"Metadata API REST request returned invalid JSON: {ex.Message}", innerException: ex);
        }
    }

    private static DeployStatus ParseDeployStatus(JsonElement el)
    {
        DeployDetails? details = el.TryGetProperty("details", out JsonElement detailsEl)
            && detailsEl.ValueKind == JsonValueKind.Object
            ? ParseDeployDetails(detailsEl)
            : null;

        var notifications = EnumerateArrayOrObject(el, "notifications")
            .Select(n => new DeployNotification(
                MessageCode: GetString(n, "messageCode") ?? string.Empty,
                MessageText: GetString(n, "messageText") ?? string.Empty))
            .ToList();

        var extensions = EnumerateArrayOrObject(el, "deployExtensionResults")
            .Select(x => new DeployExtensionResult(
                Type: GetString(x, "type") ?? string.Empty,
                Status: GetString(x, "status") ?? string.Empty,
                Message: GetString(x, "message")))
            .ToList();

        string? statusStr = GetString(el, "status");
        RequestStatus status = Enum.TryParse(statusStr, ignoreCase: true, out RequestStatus parsedStatus)
            ? parsedStatus
            : RequestStatus.Pending;

        return new DeployStatus(
            Id: GetString(el, "id") ?? string.Empty,
            Status: status,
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

    private static DeployDetails ParseDeployDetails(JsonElement el)
    {
        var failures = EnumerateArrayOrObject(el, "componentFailures").Select(ParseDeployMessage).ToList();
        var successes = EnumerateArrayOrObject(el, "componentSuccesses").Select(ParseDeployMessage).ToList();
        RunTestResult? runTestResult = el.TryGetProperty("runTestResult", out JsonElement rtrEl)
            && rtrEl.ValueKind == JsonValueKind.Object
            ? ParseRunTestResult(rtrEl)
            : null;

        return new DeployDetails(failures, successes, runTestResult);
    }

    private static DeployMessage ParseDeployMessage(JsonElement el) =>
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

    private static RunTestResult ParseRunTestResult(JsonElement el)
    {
        var coverage = EnumerateArrayOrObject(el, "codeCoverage")
            .Select(c => new CodeCoverageResult(
                Id: GetString(c, "id") ?? string.Empty,
                LocationsNotCovered: EnumerateArrayOrObject(c, "locationsNotCovered")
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

        var coverageWarnings = EnumerateArrayOrObject(el, "codeCoverageWarnings")
            .Select(w => new CodeCoverageWarning(
                Id: GetString(w, "id") ?? string.Empty,
                Message: GetString(w, "message") ?? string.Empty,
                Name: GetString(w, "name"),
                Namespace: GetString(w, "namespace")))
            .ToList();

        var failures = EnumerateArrayOrObject(el, "failures")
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

        var flowCoverage = EnumerateArrayOrObject(el, "flowCoverage")
            .Select(f => new FlowCoverageResult(
                ElementsNotCovered: EnumerateArrayOrObject(f, "elementsNotCovered")
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString() ?? string.Empty)
                    .ToList(),
                FlowId: GetString(f, "flowId") ?? string.Empty,
                FlowName: GetString(f, "flowName") ?? string.Empty,
                FlowNamespace: GetString(f, "flowNamespace"),
                NumElements: GetInt(f, "numElements"),
                NumElementsNotCovered: GetInt(f, "numElementsNotCovered"),
                ProcessType: GetString(f, "processType") ?? string.Empty))
            .ToList();

        var flowWarnings = EnumerateArrayOrObject(el, "flowCoverageWarnings")
            .Select(w => new FlowCoverageWarning(
                FlowId: GetString(w, "flowId"),
                FlowName: GetString(w, "flowName"),
                FlowNamespace: GetString(w, "flowNamespace"),
                Message: GetString(w, "message") ?? string.Empty))
            .ToList();

        var successes = EnumerateArrayOrObject(el, "successes")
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

    private static IEnumerable<JsonElement> EnumerateArrayOrObject(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            yield break;
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in el.EnumerateArray())
            {
                if (item.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    yield return item;
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.Object)
        {
            yield return el;
        }
    }

    private static string? GetString(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out JsonElement p) || p.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return p.ValueKind == JsonValueKind.String ? p.GetString() : p.GetRawText();
    }

    private static bool GetBool(JsonElement el, string name) => GetNullableBool(el, name) ?? false;

    private static bool? GetNullableBool(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out JsonElement p) || p.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return p.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(p.GetString(), out bool b) ? b : null,
            _ => null
        };
    }

    private static int GetInt(JsonElement el, string name) => GetNullableInt(el, name) ?? 0;

    private static int? GetNullableInt(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out JsonElement p) || p.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int num))
        {
            return num;
        }

        if (p.ValueKind == JsonValueKind.String
            && int.TryParse(p.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        return null;
    }

    private static double GetDouble(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out JsonElement p) || p.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return 0.0;
        }

        if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double d))
        {
            return d;
        }

        if (p.ValueKind == JsonValueKind.String
            && double.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            return parsed;
        }

        return 0.0;
    }

    private static bool IsRetryableStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static string RedactToken(string? text, string accessToken)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return string.IsNullOrEmpty(accessToken)
            ? text
            : text.Replace(accessToken, "[REDACTED]", StringComparison.Ordinal);
    }
}
