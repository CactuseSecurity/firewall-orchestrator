using FWO.Basics.OAuth;

namespace FWO.Ai.Harness.Mcp;

/// <summary>
/// Publishes the enabled servers independently of the AI model factory, and provides the OAuth tokens of their
/// revisions, which the chat runs share.
/// </summary>
/// <param name="transportHandlerFactory">Creates the transport handler of a server; one that does not follow redirects if null</param>
/// <param name="discoveryHandlerFactory">Creates the handler of OAuth discovery requests; one that does not follow redirects if null</param>
/// <param name="tokenClient">Requests the access tokens of all servers; disposed with the catalog</param>
/// <param name="timeProvider">Clock of the token and credential lifetimes; the system clock if null</param>
internal sealed class ExternalMcpServers(Func<ExternalMcpServer, HttpMessageHandler>? transportHandlerFactory = null,
    Func<HttpMessageHandler>? discoveryHandlerFactory = null, OAuthTokenClient? tokenClient = null, TimeProvider? timeProvider = null)
    : IDisposable
{
    private readonly Lock sync = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly OAuthTokenClient tokens = tokenClient ?? new OAuthTokenClient(timeProvider);
    private Dictionary<Guid, ExternalMcpServer> current = [];

    /// <summary>Creates a transport handler that keeps redirects from escaping the configured endpoint.</summary>
    internal HttpMessageHandler CreateTransportHandler(ExternalMcpServer server) =>
        transportHandlerFactory?.Invoke(server) ?? new SocketsHttpHandler { AllowAutoRedirect = false };

    /// <summary>
    /// Returns the token provider of an OAuth server revision, shared by the runs that use the revision; null for a
    /// server without OAuth. The credentials are resolved (by discovery, if configured) only if the revision keeps none.
    /// </summary>
    internal async Task<CachedOAuthTokenProvider?> GetTokenProviderAsync(ExternalMcpServer server, CancellationToken cancellationToken)
    {
        if (!server.Settings.UsesOAuth)
        {
            return null;
        }
        return await server.TokenSource.GetProviderAsync(token => CreateTokenProviderAsync(server, token), clock, cancellationToken);
    }

    /// <summary>Disposes the token client shared by the servers.</summary>
    public void Dispose() => tokens.Dispose();

    /// <summary>Copies the current server references for a chat run.</summary>
    internal List<ExternalMcpServer> GetSnapshot()
    {
        lock (sync)
        {
            return [.. current.Values];
        }
    }

    /// <summary>Replaces the catalog, preserving the identity of revisions that still have the same settings and credential.</summary>
    internal void Replace(IEnumerable<ExternalMcpServer> servers)
    {
        lock (sync)
        {
            current = servers.ToDictionary(server => server.Settings.Id, GetCurrentOrNew);
        }
    }

    /// <summary>Checks whether a server revision is still enabled.</summary>
    internal bool IsCurrent(ExternalMcpServer server)
    {
        lock (sync)
        {
            return current.TryGetValue(server.Settings.Id, out ExternalMcpServer? active) && ReferenceEquals(active, server);
        }
    }

    /// <summary>Starts an HTTP request only if the server is current at dispatch time.</summary>
    internal Task<HttpResponseMessage> Dispatch(ExternalMcpServer server, Func<Task<HttpResponseMessage>> send)
    {
        lock (sync)
        {
            if (!IsCurrent(server))
            {
                throw new InvalidOperationException("The external MCP server is no longer enabled with this configuration.");
            }
            return send();
        }
    }

    /// <summary>Resolves the credentials of a server and creates a provider that requests tokens with the shared client.</summary>
    private async Task<CachedOAuthTokenProvider> CreateTokenProviderAsync(ExternalMcpServer server, CancellationToken cancellationToken)
    {
        using HttpClient discoveryClient = ExternalMcpOAuth.CreateDiscoveryClient(discoveryHandlerFactory?.Invoke());
        OAuthClientCredentials credentials = await ExternalMcpOAuth.ResolveAsync(server, discoveryClient, cancellationToken);
        return new(tokens, credentials, clock, ownsTokenClient: false);
    }

    /// <summary>Finds the existing instance for an unchanged server.</summary>
    private ExternalMcpServer GetCurrentOrNew(ExternalMcpServer server) =>
        current.TryGetValue(server.Settings.Id, out ExternalMcpServer? active) && active.HasSameConfiguration(server) ? active : server;
}
