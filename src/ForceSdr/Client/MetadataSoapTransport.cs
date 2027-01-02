using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ForceSdr.Collections;

namespace ForceSdr.Client;

/// <summary>
/// Minimal SOAP 1.1 transport for Salesforce Metadata API matching <c>jsforce</c>'s envelope shape.
/// </summary>
internal sealed class MetadataSoapTransport
{
    public static readonly XNamespace SoapEnvNs = "http://schemas.xmlsoap.org/soap/envelope/";
    public static readonly XNamespace XsdNs = "http://www.w3.org/2001/XMLSchema";
    public static readonly XNamespace XsiNs = "http://www.w3.org/2001/XMLSchema-instance";
    public static readonly XNamespace MetadataNs = PackageManifest.MetadataNamespace;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IMetadataConnection _connection;
    private readonly HttpClient _httpClient;

    public MetadataSoapTransport(IMetadataConnection connection, HttpClient httpClient)
    {
        _connection = connection;
        _httpClient = httpClient;
    }

    public Task<XElement> InvokeAsync(
        string operationName,
        IEnumerable<XElement> bodyChildren,
        int maxRetryableErrors,
        CancellationToken cancellationToken) =>
        InvokeAndParseAsync(
            operationName,
            bodyChildren,
            maxRetryableErrors,
            static reader =>
            {
                using XmlReader sub = reader.ReadSubtree();
                return XElement.Load(sub);
            },
            cancellationToken);

    public async Task<T> InvokeAndParseAsync<T>(
        string operationName,
        IEnumerable<XElement> bodyChildren,
        int maxRetryableErrors,
        Func<XmlReader, T> parseResponse,
        CancellationToken cancellationToken)
    {
        string apiVersion = _connection.ApiVersion;
        string accessToken = await _connection.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);

        if (JwtTokenHelper.IsJwtAccessToken(accessToken)
            && TryParseApiVersion(apiVersion, out double numericVersion)
            && numericVersion < 68.0)
        {
            throw new MetadataApiException(
                "SOAP API does not support JWT-based access tokens for API versions below 68.0. " +
                "Either use API version 68.0 or later, or disable the \"Issue JSON Web Token (JWT)-based access tokens\" " +
                "setting in your Connected App or External Client App.");
        }

        string endpointUrl = $"{_connection.InstanceUrl.AbsoluteUri.TrimEnd('/')}/services/Soap/m/{apiVersion}";
        string envelopeXml = BuildEnvelope(accessToken, _connection.CallOptionsClient, operationName, bodyChildren);

        int maxAttempts = Math.Max(0, maxRetryableErrors) + 1;
        Exception? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
                {
                    Content = new StringContent(envelopeXml, Utf8NoBom, "text/xml")
                };
                request.Headers.TryAddWithoutValidation("SOAPAction", "\"\"");

                using HttpResponseMessage response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);

                if (IsRetryableStatusCode(response.StatusCode) && attempt < maxAttempts)
                {
                    lastError = new MetadataApiException(
                        $"Metadata API request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                        statusCode: response.StatusCode);
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await using Stream responseStream = await response.Content
                    .ReadAsStreamAsync(cancellationToken)
                    .ConfigureAwait(false);

                return ParseSoapResponseStream(response.StatusCode, responseStream, accessToken, parseResponse);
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

    internal static bool TryParseApiVersion(string? apiVersion, out double version) =>
        double.TryParse(apiVersion, NumberStyles.Float, CultureInfo.InvariantCulture, out version);

    internal static bool IsNilElement(XElement element)
    {
        XAttribute? nilAttr = element.Attribute(XsiNs + "nil");
        return nilAttr is not null && string.Equals(nilAttr.Value, "true", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsNilAttribute(XmlReader reader)
    {
        string? nil = reader.GetAttribute("nil", XsiNs.NamespaceName);
        return string.Equals(nil, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildEnvelope(
        string accessToken,
        string? callOptionsClient,
        string operationName,
        IEnumerable<XElement> bodyChildren)
    {
        var header = new XElement(
            SoapEnvNs + "Header",
            new XAttribute("xmlns", MetadataNs.NamespaceName),
            new XElement(
                MetadataNs + "SessionHeader",
                new XElement(MetadataNs + "sessionId", accessToken)));

        if (!string.IsNullOrEmpty(callOptionsClient))
        {
            header.Add(new XElement(
                MetadataNs + "CallOptions",
                new XElement(MetadataNs + "client", callOptionsClient)));
        }

        var operationElement = new XElement(MetadataNs + operationName, bodyChildren);

        var body = new XElement(
            SoapEnvNs + "Body",
            new XAttribute("xmlns", MetadataNs.NamespaceName),
            operationElement);

        var envelope = new XElement(
            SoapEnvNs + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soapenv", SoapEnvNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xsd", XsdNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xsi", XsiNs.NamespaceName),
            header,
            body);

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.Append(envelope.ToString(SaveOptions.DisableFormatting));
        return sb.ToString();
    }

    private static T ParseSoapResponseStream<T>(
        HttpStatusCode statusCode,
        Stream responseStream,
        string accessToken,
        Func<XmlReader, T> parseResponse)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        try
        {
            using XmlReader reader = XmlReader.Create(responseStream, settings);

            if (!reader.MoveToContent().Equals(XmlNodeType.Element))
            {
                throw new MetadataApiException(
                    $"Metadata API request failed with empty response (HTTP {(int)statusCode}).",
                    statusCode: statusCode);
            }

            int envelopeDepth = reader.Depth;
            bool foundBody = false;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == envelopeDepth)
                {
                    break;
                }

                if (reader.NodeType == XmlNodeType.Element
                    && reader.Depth == envelopeDepth + 1
                    && string.Equals(reader.LocalName, "Body", StringComparison.Ordinal))
                {
                    foundBody = true;
                    break;
                }
            }

            if (!foundBody)
            {
                throw new MetadataApiException(
                    $"Metadata API request failed: SOAP response is missing Envelope/Body (HTTP {(int)statusCode}).",
                    statusCode: statusCode);
            }

            if (reader.IsEmptyElement)
            {
                if ((int)statusCode >= 400)
                {
                    throw new MetadataApiException(
                        $"Metadata API request failed with HTTP {(int)statusCode}.",
                        statusCode: statusCode);
                }

                throw new MetadataApiException(
                    "Metadata API request failed: SOAP Body contains no response element.",
                    statusCode: statusCode);
            }

            int bodyDepth = reader.Depth;
            bool foundChild = false;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == bodyDepth)
                {
                    break;
                }

                if (reader.NodeType == XmlNodeType.Element && reader.Depth == bodyDepth + 1)
                {
                    foundChild = true;
                    break;
                }
            }

            if (!foundChild)
            {
                if ((int)statusCode >= 400)
                {
                    throw new MetadataApiException(
                        $"Metadata API request failed with HTTP {(int)statusCode}.",
                        statusCode: statusCode);
                }

                throw new MetadataApiException(
                    "Metadata API request failed: SOAP Body contains no response element.",
                    statusCode: statusCode);
            }

            if (string.Equals(reader.LocalName, "Fault", StringComparison.Ordinal))
            {
                using XmlReader faultSub = reader.ReadSubtree();
                XElement fault = XElement.Load(faultSub);
                string? faultCode = GetChildText(fault, "faultcode");
                string? faultString = GetChildText(fault, "faultstring");
                string safeFaultCode = RedactToken(faultCode, accessToken);
                string safeFaultString = RedactToken(faultString, accessToken);
                string message = string.IsNullOrEmpty(safeFaultCode)
                    ? $"Metadata API request failed: {safeFaultString}"
                    : $"Metadata API request failed: [{safeFaultCode}] {safeFaultString}";

                throw new MetadataApiException(
                    message,
                    faultCode: safeFaultCode,
                    faultString: safeFaultString,
                    statusCode: statusCode);
            }

            if ((int)statusCode >= 400)
            {
                throw new MetadataApiException(
                    $"Metadata API request failed with HTTP {(int)statusCode}.",
                    statusCode: statusCode);
            }

            return parseResponse(reader);
        }
        catch (XmlException ex)
        {
            throw new MetadataApiException(
                $"Metadata API request failed: invalid XML response ({RedactToken(ex.Message, accessToken)}).",
                statusCode: statusCode,
                innerException: ex);
        }
    }

    private static bool IsRetryableStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static string? GetChildText(XElement parent, string localName)
    {
        XElement? el = parent.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal));
        return el is null || IsNilElement(el) ? null : el.Value;
    }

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
