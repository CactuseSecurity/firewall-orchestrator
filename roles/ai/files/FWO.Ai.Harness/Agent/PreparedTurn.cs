using FWO.Ai.Harness.Mcp;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// A turn of an <see cref="FwoUserAgent"/> ready to run: the connection to the MCP server with the user's JWT, the
/// messages sent to the model, the run options with the tools and the instructions, and the slots of the tool calls
/// running at the same time. The connection and the slots are freed with the turn.
/// </summary>
internal sealed class PreparedTurn : IAsyncDisposable
{
    /// <summary>
    /// Creates a turn whose connection and messages are filled in while it is prepared.
    /// </summary>
    /// <param name="maxConcurrentToolCalls">Tool calls of the turn running at the same time; must be positive</param>
    /// <exception cref="ArgumentOutOfRangeException">The number of tool calls is not positive.</exception>
    internal PreparedTurn(int maxConcurrentToolCalls)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrentToolCalls);
        ToolCallSlots = new SemaphoreSlim(maxConcurrentToolCalls, maxConcurrentToolCalls);
    }

    /// <summary>Connection to the MCP server with the user's JWT, once connected.</summary>
    internal FwoMcpConnection? McpConnection { get; set; }

    /// <summary>Slots of the tool calls running at the same time, shared by the tools of the turn.</summary>
    internal SemaphoreSlim ToolCallSlots { get; }

    /// <summary>Messages sent to the model: the (compacted) history followed by the new input.</summary>
    internal List<ChatMessage> RunMessages { get; set; } = [];

    /// <summary>Run options with the tools and the instructions of the turn.</summary>
    internal ChatClientAgentRunOptions RunOptions { get; set; } = new();

    /// <summary>
    /// Closes the connection to the MCP server and frees the slots.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (McpConnection != null)
        {
            await McpConnection.DisposeAsync();
        }
        ToolCallSlots.Dispose();
    }
}
