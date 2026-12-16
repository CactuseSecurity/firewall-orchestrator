namespace FWO.Ai.Harness.Mcp;

/// <summary>Publishes the enabled servers independently of the AI model factory.</summary>
internal sealed class ExternalMcpServers(Func<ExternalMcpServer, HttpMessageHandler>? transportHandlerFactory = null)
{
    private readonly object sync = new();
    private Dictionary<Guid, ExternalMcpServer> current = [];

    /// <summary>Creates a transport handler that keeps redirects from escaping the configured endpoint.</summary>
    internal HttpMessageHandler CreateTransportHandler(ExternalMcpServer server) =>
        transportHandlerFactory?.Invoke(server) ?? new SocketsHttpHandler { AllowAutoRedirect = false };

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

    /// <summary>Finds the existing instance for an unchanged server.</summary>
    private ExternalMcpServer GetCurrentOrNew(ExternalMcpServer server) =>
        current.TryGetValue(server.Settings.Id, out ExternalMcpServer? active) && active.HasSameConfiguration(server) ? active : server;
}
