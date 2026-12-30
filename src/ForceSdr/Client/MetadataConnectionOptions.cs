using System.Text;
using System.Text.Json;
using ForceSdr.Collections;

namespace ForceSdr.Client;

/// <summary>
/// Decoupled connection and token-provider contract for <see cref="MetadataApiClient"/>.
/// Keeps <c>ForceSdr</c> independent of OAuth flows and CLI auth storage.
/// </summary>
public interface IMetadataConnection
{
    Uri InstanceUrl { get; }

    string ApiVersion { get; }

    string? CallOptionsClient { get; }

    ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Simple <see cref="IMetadataConnection"/> backed by either a fixed access token or a caller-supplied delegate.
/// </summary>
public sealed class StaticMetadataConnection : IMetadataConnection
{
    private readonly Func<CancellationToken, ValueTask<string>> _tokenProvider;

    public StaticMetadataConnection(
        Uri instanceUrl,
        string accessToken,
        string? apiVersion = null,
        string? callOptionsClient = null)
    {
        ArgumentNullException.ThrowIfNull(instanceUrl);
        ValidateInstanceUrl(instanceUrl);

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new ArgumentException("Access token must not be empty.", nameof(accessToken));
        }

        string captured = accessToken;
        InstanceUrl = instanceUrl;
        ApiVersion = NormalizeApiVersion(apiVersion);
        CallOptionsClient = callOptionsClient;
        _tokenProvider = _ => ValueTask.FromResult(captured);
    }

    public StaticMetadataConnection(
        Uri instanceUrl,
        Func<CancellationToken, ValueTask<string>> tokenProvider,
        string? apiVersion = null,
        string? callOptionsClient = null)
    {
        ArgumentNullException.ThrowIfNull(instanceUrl);
        ArgumentNullException.ThrowIfNull(tokenProvider);
        ValidateInstanceUrl(instanceUrl);

        InstanceUrl = instanceUrl;
        ApiVersion = NormalizeApiVersion(apiVersion);
        CallOptionsClient = callOptionsClient;
        _tokenProvider = tokenProvider;
    }

    public Uri InstanceUrl { get; }

    public string ApiVersion { get; }

    public string? CallOptionsClient { get; }

    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        _tokenProvider(cancellationToken);

    private static void ValidateInstanceUrl(Uri instanceUrl)
    {
        if (!instanceUrl.IsAbsoluteUri
            || (instanceUrl.Scheme != Uri.UriSchemeHttps && instanceUrl.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException(
                "Instance URL must be an absolute HTTP or HTTPS URI.",
                nameof(instanceUrl));
        }
    }

    private static string NormalizeApiVersion(string? apiVersion) =>
        string.IsNullOrWhiteSpace(apiVersion)
            ? PackageManifest.DefaultApiVersion
            : apiVersion.Trim();
}

/// <summary>
/// Helpers for detecting JWT-based Salesforce access tokens (matching <c>jsforce</c> <c>isJWTToken</c>).
/// </summary>
public static class JwtTokenHelper
{
    public static bool IsJwtAccessToken(string? accessToken)
    {
        if (string.IsNullOrEmpty(accessToken))
        {
            return false;
        }

        string[] parts = accessToken.Split('.');
        if (parts.Length != 3 || parts[0].Length == 0)
        {
            return false;
        }

        string header = parts[0].Replace('-', '+').Replace('_', '/');
        int mod = header.Length % 4;
        if (mod == 2)
        {
            header += "==";
        }
        else if (mod == 3)
        {
            header += "=";
        }
        else if (mod == 1)
        {
            return false;
        }

        try
        {
            byte[] decoded = System.Convert.FromBase64String(header);
            using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(decoded));
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
