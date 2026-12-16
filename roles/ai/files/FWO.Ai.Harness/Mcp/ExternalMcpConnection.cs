using FWO.Basics.OAuth;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using System.Net;
using System.Net.Http.Headers;

namespace FWO.Ai.Harness.Mcp;

/// <summary>One turn's transport to a trusted external server, independent of the FWO JWT.</summary>
internal sealed class ExternalMcpConnection(McpClient client, HttpClientTransport transport) : IAsyncDisposable
{
    internal McpClient Client { get; } = client;

    /// <summary>Opens a Streamable HTTP connection with the credentials selected for this server.</summary>
    internal static async Task<ExternalMcpConnection> OpenAsync(ExternalMcpServers catalog, ExternalMcpServer server,
        ILoggerFactory? loggerFactory, CancellationToken cancellationToken)
    {
        CachedOAuthTokenProvider? tokens = await CreateTokenProviderAsync(server, cancellationToken);
        ExternalMcpHandler handler = new(catalog, server, tokens) { InnerHandler = catalog.CreateTransportHandler(server) };
        HttpClient http = new(handler);
        HttpClientTransportOptions options = new()
        {
            Endpoint = server.Endpoint,
            TransportMode = HttpTransportMode.StreamableHttp,
            Name = FwoMcpConnection.kClientName
        };
        HttpClientTransport clientTransport = new(options, http, loggerFactory, ownsHttpClient: true);
        try
        {
            McpClient connection = await McpClient.CreateAsync(clientTransport, loggerFactory: loggerFactory, cancellationToken: cancellationToken);
            return new(connection, clientTransport);
        }
        catch
        {
            await clientTransport.DisposeAsync();
            throw;
        }
    }

    /// <summary>Closes this run's connection and releases its credential provider.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Client.DisposeAsync();
        }
        finally
        {
            await transport.DisposeAsync();
        }
    }

    /// <summary>Reads discovery metadata for OAuth configurations and creates a cache for the lifetime of the transport.</summary>
    private static async Task<CachedOAuthTokenProvider?> CreateTokenProviderAsync(ExternalMcpServer server, CancellationToken cancellationToken)
    {
        if (!server.Settings.UsesOAuth)
        {
            return null;
        }
        using HttpClient discoveryClient = new(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            MaxResponseContentBufferSize = ExternalMcpOAuth.kMaxMetadataBytes
        };
        OAuthClientCredentials credential = await ExternalMcpOAuth.ResolveAsync(server, discoveryClient, cancellationToken);
        return new(new OAuthTokenClient(), credential);
    }

    private sealed class ExternalMcpHandler(ExternalMcpServers catalog, ExternalMcpServer server, CachedOAuthTokenProvider? tokens)
        : DelegatingHandler
    {
        /// <summary>Attaches the current external token and checks the server revision immediately before sending.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != server.Endpoint || !catalog.IsCurrent(server))
            {
                throw new HttpRequestException("The external MCP endpoint is not active for this request.");
            }
            string? token = tokens == null ? null : await tokens.GetAccessTokenAsync(cancellationToken);
            request.Headers.Authorization = token == null ? null : new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage response = await catalog.Dispatch(server, () => base.SendAsync(request, cancellationToken));
            if (token != null && response.StatusCode == HttpStatusCode.Unauthorized)
            {
                tokens!.Invalidate(token);
            }
            return response;
        }

        /// <summary>Disposes the OAuth cache when the transport closes.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tokens?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
