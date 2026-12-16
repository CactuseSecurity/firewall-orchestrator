using FWO.Basics.Exceptions;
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

    /// <summary>
    /// Opens a Streamable HTTP connection with the credentials selected for this server. An OAuth server uses the token
    /// provider of its revision, which the runs share.
    /// </summary>
    internal static async Task<ExternalMcpConnection> OpenAsync(ExternalMcpServers catalog, ExternalMcpServer server,
        ILoggerFactory? loggerFactory, CancellationToken cancellationToken)
    {
        CachedOAuthTokenProvider? tokens = await catalog.GetTokenProviderAsync(server, cancellationToken);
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
            string? token = tokens == null ? null : await GetAccessTokenAsync(tokens, cancellationToken);
            request.Headers.Authorization = token == null ? null : new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage response = await catalog.Dispatch(server, () => base.SendAsync(request, cancellationToken));
            if (token != null && response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // the token, or the credentials it was made with, no longer fit the server: the next run resolves them again
                tokens!.Invalidate(token);
                server.TokenSource.MarkStale(tokens);
            }
            return response;
        }

        /// <summary>Returns the access token; if the token request fails, the next run resolves the credentials again.</summary>
        private async Task<string> GetAccessTokenAsync(CachedOAuthTokenProvider provider, CancellationToken cancellationToken)
        {
            try
            {
                return await provider.GetAccessTokenAsync(cancellationToken);
            }
            catch (OAuthTokenException)
            {
                server.TokenSource.MarkStale(provider);
                throw;
            }
        }
    }
}
