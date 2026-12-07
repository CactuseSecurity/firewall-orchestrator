namespace FWO.Ai.Harness.Mcp;

/// <summary>
/// Settings of the connection to the FWO MCP server (FWO.Ai.Mcp).
/// </summary>
public class McpConnectionSettings
{
    /// <summary>Default of <see cref="MaxConcurrentToolCalls"/>.</summary>
    public const int kDefaultMaxConcurrentToolCalls = 2;

    /// <summary>
    /// MCP endpoint, e.g. https://&lt;middleware host&gt;:8888/mcp. Must use https unless it is a loopback address,
    /// as the user's JWT is sent to it.
    /// </summary>
    public required Uri Endpoint { get; init; }

    /// <summary>
    /// Returns the JWT of the calling FWO user. It is asked for on every HTTP request, so a renewed token is used
    /// as soon as it is available. The MCP server applies this user's roles to the tools and prompts.
    /// </summary>
    public required Func<CancellationToken, ValueTask<string>> AccessTokenProvider { get; init; }

    /// <summary>Timeout for connecting to the MCP server; the MCP client's default if not set.</summary>
    public TimeSpan? ConnectionTimeout { get; init; }

    /// <summary>
    /// Tool calls of a run sent to the MCP server at the same time, when the model asks for several in one step; the
    /// others wait. The MCP server runs two requests of a user at a time by default
    /// (FWO.Ai.Mcp, McpRateLimitSettings.kDefaultConcurrentRequests) and queues a few more. Must be positive.
    /// </summary>
    public int MaxConcurrentToolCalls { get; init; } = kDefaultMaxConcurrentToolCalls;
}
