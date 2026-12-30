using System.Net;

namespace ForceSdr.Client;

/// <summary>
/// Exception thrown when a Salesforce Metadata API SOAP operation fails, returns a SOAP fault,
/// or violates a client-side API version guard.
/// </summary>
public sealed class MetadataApiException : Exception
{
    public MetadataApiException(
        string message,
        string? faultCode = null,
        string? faultString = null,
        HttpStatusCode? statusCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        FaultCode = faultCode;
        FaultString = faultString;
        StatusCode = statusCode;
    }

    public string? FaultCode { get; }

    public string? FaultString { get; }

    public HttpStatusCode? StatusCode { get; }
}
