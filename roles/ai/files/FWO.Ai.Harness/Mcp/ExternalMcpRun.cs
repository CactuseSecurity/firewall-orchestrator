using FWO.Logging;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using System.Collections.Concurrent;

namespace FWO.Ai.Harness.Mcp;

/// <summary>Loads external MCP tools and owns their connections for one AG-UI chat run.</summary>
internal sealed class ExternalMcpRun(ExternalMcpServers servers) : IAsyncDisposable
{
    private static readonly TimeSpan kDiscoveryTimeout = TimeSpan.FromSeconds(8);
    private const int kConcurrentDiscoveries = 8;
    private readonly List<ExternalMcpConnection> connections = [];

    /// <summary>Gets the catalog of active tools, isolating errors from unavailable external servers.</summary>
    internal async Task<List<AITool>> LoadToolsAsync(ILoggerFactory? loggerFactory, CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(kDiscoveryTimeout);
        ConcurrentDictionary<Guid, ServerTools> catalogs = await DiscoverServersAsync(loggerFactory, deadline.Token);
        List<AITool> tools = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (ServerTools catalog in catalogs.OrderBy(entry => entry.Key).Select(entry => entry.Value))
        {
            connections.Add(catalog.Connection);
            AddServerTools(catalog, tools, names);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return tools;
    }

    /// <summary>Limits concurrent discovery requests and preserves results completed before the turn's deadline.</summary>
    private async Task<ConcurrentDictionary<Guid, ServerTools>> DiscoverServersAsync(ILoggerFactory? loggerFactory, CancellationToken cancellationToken)
    {
        ConcurrentDictionary<Guid, ServerTools> discovered = new();
        ParallelOptions options = new() { MaxDegreeOfParallelism = kConcurrentDiscoveries, CancellationToken = cancellationToken };
        try
        {
            await Parallel.ForEachAsync(servers.GetSnapshot(), options, async (server, token) =>
            {
                ServerTools? catalog = await LoadServerAsync(server, loggerFactory, token);
                if (catalog != null)
                {
                    discovered.TryAdd(server.Settings.Id, catalog);
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller distinguishes the discovery deadline from cancellation of the run after collecting the open connections.
        }
        return discovered;
    }

    /// <summary>Checks whether an external tool's server still has the same active configuration.</summary>
    internal bool IsCurrent(ExternalMcpServer server) => servers.IsCurrent(server);

    /// <summary>Releases every connection opened by this run.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (ExternalMcpConnection connection in connections)
        {
            await DisposeConnectionAsync(connection);
        }
    }

    /// <summary>Adds external tools under their provider-compatible names.</summary>
    private static void AddServerTools(ServerTools catalog, List<AITool> tools, HashSet<string> names)
    {
        foreach (McpClientTool clientTool in catalog.Tools)
        {
            ExternalMcpTool tool = new(catalog.Server, clientTool);
            if (names.Add(tool.Name))
            {
                tools.Add(tool);
            }
        }
    }

    /// <summary>Connects and lists tools within the discovery deadline.</summary>
    private async Task<ServerTools?> LoadServerAsync(ExternalMcpServer server, ILoggerFactory? loggerFactory, CancellationToken cancellationToken)
    {
        ExternalMcpConnection? connection = null;
        try
        {
            connection = await ExternalMcpConnection.OpenAsync(servers, server, loggerFactory, cancellationToken);
            IList<McpClientTool> tools = await connection.Client.ListToolsAsync(cancellationToken: cancellationToken);
            return new(server, connection, tools);
        }
        catch (Exception exception)
        {
            Log.WriteWarning("External MCP", $"Tools could not be loaded from server {server.Settings.Id} ({exception.GetType().Name}).");
            if (connection != null)
            {
                await DisposeConnectionAsync(connection);
            }
            return null;
        }
    }

    /// <summary>Closes an external transport without letting a server error interrupt cleanup of the other servers.</summary>
    private static async Task DisposeConnectionAsync(ExternalMcpConnection connection)
    {
        try
        {
            await connection.DisposeAsync();
        }
        catch (Exception exception)
        {
            Log.WriteWarning("External MCP", $"An external MCP connection could not be closed ({exception.GetType().Name}).");
        }
    }

    private sealed record ServerTools(ExternalMcpServer Server, ExternalMcpConnection Connection, IList<McpClientTool> Tools);
}
