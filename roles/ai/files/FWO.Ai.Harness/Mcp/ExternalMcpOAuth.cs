using FWO.Basics.OAuth;
using FWO.Data.Ai;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FWO.Ai.Harness.Mcp;

/// <summary>Resolves the token endpoint and resource indicator for an external MCP service account.</summary>
internal static partial class ExternalMcpOAuth
{
    private const string kProtectedResourcePath = "/.well-known/oauth-protected-resource";
    private const string kAuthorizationServerPath = "/.well-known/oauth-authorization-server";
    private const string kOpenIdPath = "/.well-known/openid-configuration";
    private const string kSecretBasic = "client_secret_basic";
    private const string kSecretPost = "client_secret_post";
    internal const int kMaxMetadataBytes = 64 * 1024;

    [GeneratedRegex(@"(?:^|,)\s*resource_metadata\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase, 100)]
    private static partial Regex ResourceMetadataParameter();

    [GeneratedRegex(@"(?:^|,)\s*scope\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase, 100)]
    private static partial Regex ScopeParameter();

    /// <summary>
    /// Creates the client for discovery requests: it does not follow redirects and refuses metadata larger than
    /// <see cref="kMaxMetadataBytes"/>.
    /// </summary>
    /// <param name="handler">Handler to send the requests with; by default one that does not follow redirects</param>
    internal static HttpClient CreateDiscoveryClient(HttpMessageHandler? handler = null) =>
        new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { MaxResponseContentBufferSize = kMaxMetadataBytes };

    /// <summary>Returns the credentials for the manually configured or discovered token endpoint.</summary>
    internal static async Task<OAuthClientCredentials> ResolveAsync(ExternalMcpServer server, HttpClient httpClient, CancellationToken cancellationToken)
    {
        ExternalMcpServerSettings settings = server.Settings;
        if (settings.AuthMode == ExternalMcpServerSettings.kOAuthManual)
        {
            return new(new Uri(settings.TokenEndpoint!), server.ClientId, server.ClientSecret, settings.OAuthScope,
                new Uri(GetConfiguredResource(settings)), settings.OAuthUseBasic);
        }

        (JsonDocument resourceDocument, string? advertisedScope) = await ReadResourceMetadataAsync(server.Endpoint, httpClient, cancellationToken);
        using JsonDocument resourceMetadata = resourceDocument;
        Uri resource = GetResource(server, resourceMetadata.RootElement);
        string issuer = settings.OAuthIssuer!;
        if (!ReadValues(resourceMetadata.RootElement, "authorization_servers").Contains(issuer, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("The MCP resource does not advertise the configured OAuth issuer.");
        }
        using JsonDocument issuerMetadata = await ReadIssuerMetadataAsync(new Uri(issuer), httpClient, cancellationToken);
        return CreateCredentials(server, issuerMetadata.RootElement, resource, settings.OAuthScope ?? advertisedScope);
    }

    /// <summary>Uses the Bearer challenge first, then the path-specific and origin-wide metadata locations.</summary>
    private static async Task<(JsonDocument Document, string? Scope)> ReadResourceMetadataAsync(
        Uri endpoint, HttpClient httpClient, CancellationToken cancellationToken)
    {
        using HttpRequestMessage probe = new(HttpMethod.Get, endpoint);
        probe.Headers.Accept.ParseAdd("text/event-stream");
        using HttpResponseMessage response = await httpClient.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        string? challenge = response.StatusCode == HttpStatusCode.Unauthorized
            ? response.Headers.WwwAuthenticate.FirstOrDefault(header => string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))?.Parameter
            : null;
        Match? metadata = challenge == null ? null : ResourceMetadataParameter().Match(challenge);
        if (metadata is { Success: true })
        {
            Uri metadataUri = RequireHttps(metadata.Groups[1].Value);
            JsonDocument advertised = await ReadMetadataAsync(httpClient, metadataUri, cancellationToken)
                ?? throw new InvalidOperationException("The advertised MCP resource metadata is unavailable.");
            return (advertised, GetScope(advertised, challenge));
        }
        string path = endpoint.AbsolutePath == "/" ? "" : endpoint.AbsolutePath;
        Uri pathMetadata = AtPath(endpoint, kProtectedResourcePath + path);
        JsonDocument? document = await ReadMetadataAsync(httpClient, pathMetadata, cancellationToken);
        if (document == null && path.Length > 0)
        {
            document = await ReadMetadataAsync(httpClient, AtPath(endpoint, kProtectedResourcePath), cancellationToken);
        }
        if (document == null)
        {
            throw new InvalidOperationException("The MCP resource metadata is unavailable.");
        }
        return (document, GetScope(document, challenge));
    }

    /// <summary>Reads default scopes from the challenge or protected resource metadata.</summary>
    private static string? GetScope(JsonDocument document, string? challenge)
    {
        Match? advertisedScope = challenge == null ? null : ScopeParameter().Match(challenge);
        if (advertisedScope is { Success: true })
        {
            return advertisedScope.Groups[1].Value;
        }
        return string.Join(" ", ReadValues(document.RootElement, "scopes_supported"));
    }

    /// <summary>Reads authorization server or OpenID metadata for the issuer pinned by the administrator.</summary>
    private static async Task<JsonDocument> ReadIssuerMetadataAsync(Uri issuer, HttpClient httpClient, CancellationToken cancellationToken)
    {
        string path = issuer.AbsolutePath.TrimEnd('/');
        Uri[] locations = [AtPath(issuer, kAuthorizationServerPath + path), AtPath(issuer, kOpenIdPath + path), AtPath(issuer, path + kOpenIdPath)];
        foreach (Uri location in locations.Distinct())
        {
            JsonDocument? document = await ReadMetadataAsync(httpClient, location, cancellationToken);
            if (document != null)
            {
                return document;
            }
        }
        throw new InvalidOperationException("The OAuth issuer metadata is unavailable.");
    }

    /// <summary>Checks that the issuer and token endpoint fit the configured credential and selects the secret transport.</summary>
    private static OAuthClientCredentials CreateCredentials(ExternalMcpServer server, JsonElement metadata, Uri resource, string? scope)
    {
        if (!string.Equals(ReadString(metadata, "issuer"), server.Settings.OAuthIssuer, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The OAuth issuer metadata does not match the configured issuer.");
        }
        List<string> methods = ReadValues(metadata, "token_endpoint_auth_methods_supported");
        bool useBasic = methods.Count == 0 || methods.Contains(kSecretBasic);
        if (!useBasic && !methods.Contains(kSecretPost))
        {
            throw new InvalidOperationException("The OAuth issuer does not accept a client secret.");
        }
        Uri tokenEndpoint = RequireHttps(ReadString(metadata, "token_endpoint"));
        return new(tokenEndpoint, server.ClientId, server.ClientSecret, scope, resource, useBasic);
    }

    /// <summary>Checks that the advertised resource identifies the configured MCP server.</summary>
    private static Uri GetResource(ExternalMcpServer server, JsonElement metadata)
    {
        Uri resource = RequireHttps(ReadString(metadata, "resource"));
        Uri expected = new(GetConfiguredResource(server.Settings));
        if (!resource.Equals(expected))
        {
            throw new InvalidOperationException("The MCP resource metadata does not match the configured resource URI.");
        }
        return resource;
    }

    /// <summary>Returns the optional resource override or the MCP endpoint as its default identifier.</summary>
    private static string GetConfiguredResource(ExternalMcpServerSettings settings) =>
        string.IsNullOrEmpty(settings.OAuthResource) ? settings.Endpoint : settings.OAuthResource;

    /// <summary>Reads a bounded, successful metadata response.</summary>
    private static async Task<JsonDocument?> ReadMetadataAsync(HttpClient client, Uri uri, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(uri, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }
        await using Stream content = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);
    }

    /// <summary>Returns a well-known path on an endpoint's origin.</summary>
    private static Uri AtPath(Uri endpoint, string path) => new UriBuilder(endpoint) { Path = path, Query = "", Fragment = "" }.Uri;

    /// <summary>Rejects metadata URLs that cannot safely be used for HTTPS requests.</summary>
    private static Uri RequireHttps(string? value) => ExternalMcpServerSettings.IsHttpsUri(value)
        ? new Uri(value!) : throw new InvalidOperationException("OAuth discovery returned an invalid HTTPS URL.");

    /// <summary>Reads a string from a metadata object.</summary>
    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads an array of strings from a metadata object.</summary>
    private static List<string> ReadValues(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
            : [];
}
